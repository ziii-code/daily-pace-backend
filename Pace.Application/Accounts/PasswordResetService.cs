using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using Pace.Domain.Entities;

namespace Pace.Application.Accounts;

public class ForgotPasswordRequest
{
    [Required, StringLength(User.EmailMaxLength)]
    public string Email { get; init; } = "";
}

public sealed class VerifyResetCodeRequest : ForgotPasswordRequest
{
    [Required, RegularExpression("[0-9]{6}")]
    public string Code { get; init; } = "";
}

public sealed class ResetPasswordRequest
{
    [Required, StringLength(256)]
    public string ResetToken { get; init; } = "";

    [Required, StringLength(RegistrationService.PasswordMaxLength, MinimumLength = RegistrationService.PasswordMinLength)]
    public string NewPassword { get; init; } = "";

    [Required, StringLength(RegistrationService.PasswordMaxLength), Compare(nameof(NewPassword))]
    public string ConfirmPassword { get; init; } = "";
}

public sealed record ForgotPasswordResponse(string Message);

public sealed record ResetGrantResponse(string ResetToken, int ExpiresIn)
{
    public override string ToString() => nameof(ResetGrantResponse);
}

public interface IPasswordRecoveryEmailSender
{
    Task<bool> SendResetCodeAsync(string email, string name, string code, CancellationToken cancellationToken);
    Task<bool> SendPasswordChangedAsync(string email, string name, CancellationToken cancellationToken);
}

public interface IPasswordResetSecrets
{
    bool IsConfigured { get; }
    byte[] CodeDigest(Guid userId, Guid challengeId, string code);
    byte[] GrantDigest(Guid userId, Guid challengeId, string token);
    string GenerateGrant(Guid challengeId);
    bool TryReadChallenge(string token, out Guid challengeId);
}

public interface IPasswordResetStore
{
    Task<Guid?> FindOwnerAsync(Guid challengeId, CancellationToken cancellationToken);
    Task<PasswordResetChallenge?> FindAsync(Guid userId, Guid challengeId, CancellationToken cancellationToken);
    Task<List<PasswordResetChallenge>> RecentAsync(Guid userId, DateTime since, CancellationToken cancellationToken);
    Task<int> CountAttemptsAsync(Guid userId, DateTime since, CancellationToken cancellationToken);
    void Add(PasswordResetChallenge challenge);
    void Add(PasswordResetAttempt attempt);
}

public sealed class PasswordResetService(ILoginStore users, ISessionStore sessions, IPasswordResetStore resets,
    IPasswordResetSecrets secrets, PasswordCredentialUpdater credentials, IPasswordRecoveryEmailSender emailSender,
    TimeProvider clock, ITransactionalEmail? outbox = null)
{
    public async Task IssueAsync(string email, CancellationToken cancellationToken)
    {
        if (!secrets.IsConfigured || await FindUserIdAsync(email, cancellationToken) is not { } userId)
        {
            return;
        }

        var delivery = await sessions.WithAccountLockAsync<Delivery>(userId, async user =>
        {
            if (!Eligible(user))
            {
                return null;
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var recent = await resets.RecentAsync(userId, now.AddHours(-1), cancellationToken);
            if (recent.Count >= 5 || recent.Any(item => item.CreatedAt > now.AddSeconds(-60)))
            {
                return null;
            }

            string code;
            do
            {
                code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
            }
            while (recent.Any(item => CryptographicOperations.FixedTimeEquals(
                item.CodeDigest, secrets.CodeDigest(userId, item.Id, code))));

            foreach (var challenge in recent)
            {
                challenge.Invalidate(now);
            }

            var id = Guid.NewGuid();
            resets.Add(new PasswordResetChallenge(id, userId, secrets.CodeDigest(userId, id, code), now));
            outbox?.Stage(user, EmailPurpose.Recovery, id, code, now);
            return new Delivery(user.Email, user.DisplayName, code);
        }, cancellationToken);

        if (outbox is null && delivery is not null)
        {
            await emailSender.SendResetCodeAsync(delivery.Email, delivery.Name, delivery.Code!, cancellationToken);
        }
    }

    public async Task<ResetGrantResponse?> VerifyAsync(string email, string code, CancellationToken cancellationToken)
    {
        if (!secrets.IsConfigured || await FindUserIdAsync(email, cancellationToken) is not { } userId)
        {
            return null;
        }

        return await sessions.WithAccountLockAsync<ResetGrantResponse>(userId, async user =>
        {
            if (!Eligible(user))
            {
                return null;
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var recent = await resets.RecentAsync(userId, now.AddMinutes(-10), cancellationToken);
            var challenge = recent.SingleOrDefault(item => item.CanVerifyCode(now));
            if (challenge is null || await resets.CountAttemptsAsync(userId, now.AddHours(-1), cancellationToken) >= 20)
            {
                return null;
            }

            resets.Add(new PasswordResetAttempt(userId, now));
            if (!CryptographicOperations.FixedTimeEquals(challenge.CodeDigest, secrets.CodeDigest(userId, challenge.Id, code)))
            {
                challenge.RegisterIncorrectAttempt();
                return null;
            }

            var token = secrets.GenerateGrant(challenge.Id);
            challenge.IssueGrant(secrets.GrantDigest(userId, challenge.Id, token), now);
            return new ResetGrantResponse(token, 600);
        }, cancellationToken);
    }

    public async Task<bool> ResetAsync(string token, string password, CancellationToken cancellationToken)
    {
        if (!secrets.IsConfigured || !secrets.TryReadChallenge(token, out var challengeId) ||
            await resets.FindOwnerAsync(challengeId, cancellationToken) is not { } userId)
        {
            return false;
        }

        var notification = await sessions.WithAccountLockAsync<Delivery>(userId, async user =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var challenge = await resets.FindAsync(userId, challengeId, cancellationToken);
            if (!Eligible(user) || challenge is null || !challenge.CanRedeemGrant(now) ||
                !CryptographicOperations.FixedTimeEquals(challenge.GrantDigest!, secrets.GrantDigest(userId, challengeId, token)))
            {
                return null;
            }

            challenge.ConsumeGrant(now);
            await credentials.UpdateAsync(user, password, now, "password-reset", cancellationToken);
            return new Delivery(user.Email, user.DisplayName, null);
        }, cancellationToken);

        if (notification is null)
        {
            return false;
        }

        if (outbox is null)
            await emailSender.SendPasswordChangedAsync(notification.Email, notification.Name, cancellationToken);
        return true;
    }

    private async Task<Guid?> FindUserIdAsync(string email, CancellationToken cancellationToken) =>
        (await users.FindAsync(User.NormalizeEmail(email), cancellationToken))?.Id;

    private static bool Eligible(User user) => user.IsActive && user.IsEmailVerified;

    private sealed class Delivery(string email, string name, string? code)
    {
        public string Email { get; } = email;
        public string Name { get; } = name;
        public string? Code { get; } = code;
    }
}
