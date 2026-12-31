using System.Globalization;
using System.Security.Cryptography;
using Pace.Domain.Entities;

namespace Pace.Application.Accounts;

public interface IEmailSender
{
    Task<bool> SendVerificationAsync(string email, string displayName, string code, CancellationToken cancellationToken);
}

public interface IVerificationCodeProtector
{
    bool IsConfigured { get; }
    byte[] Digest(Guid userId, Guid challengeId, string code);
}

public interface IEmailVerificationStore
{
    Task<bool> UpdateAccountAsync(string normalizedEmail, DateTime since,
        Func<User, List<EmailVerificationCode>, bool> update, CancellationToken cancellationToken);
}

public sealed class EmailVerificationService(
    IEmailVerificationStore store, IVerificationCodeProtector protector, IEmailSender sender, TimeProvider clock,
    ITransactionalEmail? outbox = null)
{
    public async Task IssueAsync(string email, bool isResend, CancellationToken cancellationToken)
    {
        if (!protector.IsConfigured)
        {
            return;
        }

        string? code = null;
        User? recipient = null;
        var issued = await store.UpdateAccountAsync(User.NormalizeEmail(email), clock.GetUtcNow().UtcDateTime.AddHours(-1),
            (user, challenges) =>
            {
                var now = clock.GetUtcNow().UtcDateTime;
                if (challenges.Any(challenge => challenge.CreatedAt > now.AddSeconds(-60)) ||
                    (isResend && challenges.Count(challenge => challenge.IsResend && challenge.CreatedAt > now.AddHours(-1)) >= 5))
                {
                    return false;
                }

                do
                {
                    code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
                }
                while (challenges.Any(challenge => CryptographicOperations.FixedTimeEquals(
                    challenge.CodeHash, protector.Digest(user.Id, challenge.Id, code))));

                foreach (var challenge in challenges)
                {
                    challenge.Invalidate(now);
                }

                var id = Guid.NewGuid();
                challenges.Add(new EmailVerificationCode(id, user.Id, protector.Digest(user.Id, id, code), now, isResend));
                outbox?.Stage(user, EmailPurpose.Verification, id, code, now);
                recipient = user;
                return true;
            }, cancellationToken);

        if (outbox is null && issued && recipient is not null && code is not null)
        {
            await sender.SendVerificationAsync(recipient.Email, recipient.DisplayName, code, cancellationToken);
        }
    }

    public Task<bool> VerifyAsync(string email, string code, CancellationToken cancellationToken) =>
        !protector.IsConfigured ? Task.FromResult(false) :
        store.UpdateAccountAsync(User.NormalizeEmail(email), clock.GetUtcNow().UtcDateTime.AddHours(-1),
            (user, challenges) =>
            {
                var now = clock.GetUtcNow().UtcDateTime;
                var challenge = challenges.OrderByDescending(item => item.CreatedAt).FirstOrDefault();
                if (challenge is null || !challenge.IsUsable(now) ||
                    challenges.Where(item => item.CreatedAt > now.AddHours(-1)).Sum(item => item.AttemptCount) >= 20)
                {
                    return false;
                }

                var digest = protector.Digest(user.Id, challenge.Id, code);
                if (!CryptographicOperations.FixedTimeEquals(digest, challenge.CodeHash))
                {
                    challenge.RecordIncorrectAttempt(now);
                    return false;
                }

                challenge.Consume(now);
                user.VerifyEmail(now);
                return true;
            }, cancellationToken);
}
