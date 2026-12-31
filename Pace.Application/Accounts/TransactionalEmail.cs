using Pace.Domain.Entities;

namespace Pace.Application.Accounts;

public enum EmailPurpose { Verification = 1, Recovery = 2, PasswordChanged = 3 }

public interface ITransactionalEmail
{
    void Stage(User user, EmailPurpose purpose, Guid? challengeId, string? code, DateTime now);
}

public interface IEmailIntake
{
    Task<bool> EnqueueAsync(EmailPurpose purpose, string email, CancellationToken token);
    Task<RegistrationResult> RegisterAsync(RegistrationRequest request, CancellationToken token);
}

public sealed class EmailCapacityException : Exception;
