using System.ComponentModel.DataAnnotations;
using Pace.Domain.Entities;

namespace Pace.Application.Accounts;

public sealed class LoginRequest
{
    [Required, StringLength(User.EmailMaxLength)]
    public string Email { get; init; } = "";

    [Required, StringLength(RegistrationService.PasswordMaxLength)]
    public string Password { get; init; } = "";
}

public sealed record LoginResponse(string AccessToken, string TokenType, int ExpiresIn)
{
    public override string ToString() => nameof(LoginResponse);
}

public sealed record AccountProfile(Guid Id, string FirstName, string LastName, string? Nickname,
    string DisplayName, string Email, bool IsEmailVerified, string? ProfilePictureUrl = null)
{
    public const string PictureUrl = "/api/users/me/profile-picture";
}

public interface ILoginStore
{
    Task<User?> FindAsync(string normalizedEmail, CancellationToken cancellationToken);
}

public interface ILoginPasswordVerifier
{
    bool Verify(User? user, string password, out string? upgradedHash);
}

public interface IAccessTokenService
{
    LoginResponse Create(Guid userId, Guid sessionId);
}

public interface ICurrentUser
{
    Guid? UserId { get; }
    Guid? SessionId { get; }
    AccountProfile? Profile { get; }
}

public sealed class LoginService(ILoginStore users, ILoginPasswordVerifier passwords, SessionService sessions)
{
    public Task<TokenResponse?> LoginAsync(string normalizedEmail, string password, CancellationToken cancellationToken) =>
        LoginAsync(normalizedEmail, password, sessions.StartAsync, cancellationToken);

    public Task<BrowserSessionIssue?> LoginBrowserAsync(string normalizedEmail, string password,
        CancellationToken cancellationToken) =>
        LoginAsync(normalizedEmail, password, sessions.StartBrowserAsync, cancellationToken);

    private async Task<T?> LoginAsync<T>(string normalizedEmail, string password,
        Func<Guid, string, string?, CancellationToken, Task<T?>> start, CancellationToken cancellationToken) where T : class
    {
        var user = await users.FindAsync(normalizedEmail, cancellationToken);
        var valid = passwords.Verify(user, password, out var upgradedHash);
        if (!valid || user is null || !user.IsActive || !user.IsEmailVerified)
        {
            return null;
        }

        var session = await start(user.Id, user.PasswordHash, upgradedHash, cancellationToken);
        if (session is not null)
        {
            return session;
        }

        // A concurrent hash upgrade can preserve the same password. Verify the new snapshot
        // outside the lock and require that exact snapshot again during session creation.
        var current = await users.FindAsync(normalizedEmail, cancellationToken);
        if (current is null || current.Id != user.Id || !current.IsActive || !current.IsEmailVerified ||
            current.PasswordHash == user.PasswordHash || !passwords.Verify(current, password, out upgradedHash))
        {
            return null;
        }

        return await start(current.Id, current.PasswordHash, upgradedHash, cancellationToken);
    }
}
