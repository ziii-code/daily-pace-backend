using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Pace.Domain.Entities;

namespace Pace.Application.Accounts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ChangePasswordRequest : IValidatableObject
{
    [Required, StringLength(RegistrationService.PasswordMaxLength)]
    public string CurrentPassword { get; init; } = "";

    [Required, StringLength(RegistrationService.PasswordMaxLength, MinimumLength = RegistrationService.PasswordMinLength)]
    public string NewPassword { get; init; } = "";

    [Required, StringLength(RegistrationService.PasswordMaxLength), Compare(nameof(NewPassword))]
    public string ConfirmPassword { get; init; } = "";

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.Equals(CurrentPassword, NewPassword, StringComparison.Ordinal))
        {
            yield return new("The new password must differ from the current password.", [nameof(NewPassword)]);
        }
    }
}

public enum PasswordChangeResult
{
    Unauthorized,
    IncorrectPassword,
    Changed
}

public sealed class PasswordChangeService(ICurrentUser current, ISessionStore sessions, ILoginPasswordVerifier verifier,
    PasswordCredentialUpdater credentials, IPasswordRecoveryEmailSender email, TimeProvider clock,
    ITransactionalEmail? outbox = null)
{
    public async Task<PasswordChangeResult> ChangeAsync(ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        if (current.UserId is not { } userId || current.SessionId is not { } sessionId)
        {
            return PasswordChangeResult.Unauthorized;
        }

        var incorrectPassword = false;
        var recipient = await sessions.WithAccountLockAsync<AccountProfile>(userId, async user =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var profile = await sessions.FindEligibleProfileAsync(userId, sessionId, now, cancellationToken);
            if (profile is null)
            {
                return null;
            }

            if (!verifier.Verify(user, request.CurrentPassword, out _))
            {
                incorrectPassword = true;
                return null;
            }

            await credentials.UpdateAsync(user, request.NewPassword, clock.GetUtcNow().UtcDateTime,
                "password-change", cancellationToken);
            return profile;
        }, cancellationToken);

        if (recipient is null)
        {
            return incorrectPassword ? PasswordChangeResult.IncorrectPassword : PasswordChangeResult.Unauthorized;
        }

        if (outbox is null)
            await email.SendPasswordChangedAsync(recipient.Email, recipient.DisplayName, cancellationToken);
        return PasswordChangeResult.Changed;
    }
}

public sealed class PasswordCredentialUpdater(IPasswordResetStore resets, ISessionStore sessions,
    IRegistrationPasswordHasher passwords, ITransactionalEmail? outbox = null)
{
    // Both callers hold the account lock, and the session store owns the transaction.
    internal async Task UpdateAsync(User user, string password, DateTime now, string reason,
        CancellationToken cancellationToken)
    {
        user.ChangePasswordHash(passwords.Hash(user.Email, password), now);
        // A recovery code lives for ten minutes, followed by a grant of up to ten minutes.
        foreach (var challenge in await resets.RecentAsync(user.Id, now.AddMinutes(-20), cancellationToken))
        {
            challenge.Invalidate(now);
        }

        await sessions.RevokeAsync(user.Id, null, now, reason, cancellationToken);
        outbox?.Stage(user, EmailPurpose.PasswordChanged, null, null, now);
    }
}
