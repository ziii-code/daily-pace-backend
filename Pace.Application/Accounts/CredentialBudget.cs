namespace Pace.Application.Accounts;

public enum CredentialAction { Login = 1, PasswordChange = 2 }

public interface ICredentialBudget
{
    // Zero admits the operation. Positive values are the Retry-After delay in seconds.
    Task<int> AcquireAsync(CredentialAction action, string address, string account, CancellationToken token);
}

public sealed class CredentialBudgetUnavailableException : Exception;
