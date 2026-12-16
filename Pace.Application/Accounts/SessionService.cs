using System.ComponentModel.DataAnnotations;
using Pace.Domain.Entities;

namespace Pace.Application.Accounts;

public sealed class RefreshTokenRequest
{
    [Required, StringLength(512)]
    public string RefreshToken { get; init; } = "";
}

public sealed record TokenResponse(string AccessToken, string TokenType, int ExpiresIn,
    string RefreshToken, int RefreshTokenExpiresIn)
{
    public override string ToString() => nameof(TokenResponse);
}

public interface IRefreshTokenSecrets
{
    (string Value, byte[] Digest) Generate();
    byte[] Digest(string value);
}

public interface ISessionStore
{
    Task<Guid?> FindOwnerAsync(byte[] digest, CancellationToken cancellationToken);
    Task<T?> WithAccountLockAsync<T>(Guid userId, Func<User, Task<T?>> operation, CancellationToken cancellationToken)
        where T : class;
    Task<(UserSession Session, RefreshToken Token)?> FindTrackedAsync(
        Guid userId, byte[] digest, CancellationToken cancellationToken);
    void Add(UserSession session);
    void Add(RefreshToken token);
    Task RevokeAsync(Guid userId, Guid? sessionId, DateTime now, string reason, CancellationToken cancellationToken);
    Task<AccountProfile?> FindEligibleProfileAsync(Guid userId, Guid sessionId, DateTime now,
        CancellationToken cancellationToken);
}

public sealed class SessionService(ISessionStore store, IRefreshTokenSecrets secrets,
    IAccessTokenService accessTokens, TimeProvider clock)
{
    public Task<TokenResponse?> StartAsync(Guid userId, string verifiedHash, string? upgradedHash,
        CancellationToken cancellationToken) => StartAsync(userId, verifiedHash, upgradedHash, (user, now) =>
        {
            var session = new UserSession(user.Id, now);
            store.Add(session);
            var response = Issue(session, now, out var token);
            store.Add(token);
            return response;
        }, cancellationToken);

    public Task<BrowserSessionIssue?> StartBrowserAsync(Guid userId, string verifiedHash, string? upgradedHash,
        CancellationToken cancellationToken) => StartAsync(userId, verifiedHash, upgradedHash, (user, now) =>
        {
            var credential = BrowserSessionSecrets.Create();
            // Match the stored DATETIME(6) so login and restore report the same expiry.
            now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
            var session = new UserSession(user.Id, now, BrowserSessionSecrets.Digest(credential));
            store.Add(session);
            var profile = new AccountProfile(user.Id, user.FirstName, user.LastName, user.Nickname,
                user.Nickname ?? user.FirstName, user.Email, user.IsEmailVerified,
                user.ProfilePictureId is null ? null : AccountProfile.PictureUrl);
            return new BrowserSessionIssue(credential, new(profile, BrowserSessionSecrets.Csrf(credential),
                new DateTimeOffset(session.ExpiresAt, TimeSpan.Zero)));
        }, cancellationToken);

    private Task<T?> StartAsync<T>(Guid userId, string verifiedHash, string? upgradedHash,
        Func<User, DateTime, T> create, CancellationToken cancellationToken) where T : class =>
        store.WithAccountLockAsync<T>(userId, user =>
        {
            if (!user.IsActive || !user.IsEmailVerified ||
                !string.Equals(user.PasswordHash, verifiedHash, StringComparison.Ordinal))
            {
                return Task.FromResult<T?>(null);
            }

            var now = clock.GetUtcNow().UtcDateTime;
            if (upgradedHash is not null)
            {
                user.ChangePasswordHash(upgradedHash, now);
            }
            return Task.FromResult<T?>(create(user, now));
        }, cancellationToken);

    public async Task<TokenResponse?> RefreshAsync(string value, CancellationToken cancellationToken)
    {
        if (!IsOpaqueToken(value))
        {
            return null;
        }

        var digest = secrets.Digest(value);
        var owner = await store.FindOwnerAsync(digest, cancellationToken);
        if (owner is not { } userId)
        {
            return null;
        }

        return await store.WithAccountLockAsync<TokenResponse>(userId, async user =>
        {
            var found = await store.FindTrackedAsync(userId, digest, cancellationToken);
            var now = clock.GetUtcNow().UtcDateTime;
            if (found is not { } pair || !pair.Session.IsActiveAt(now))
            {
                return null;
            }

            var (session, token) = pair;
            if (token.ConsumedAt is not null)
            {
                await store.RevokeAsync(userId, session.Id, now, "refresh-reuse", cancellationToken);
                return null;
            }

            if (token.RevokedAt is not null || token.ExpiresAt - now < TimeSpan.FromSeconds(1) ||
                !user.IsActive || !user.IsEmailVerified)
            {
                return null;
            }

            var response = Issue(session, now, out var replacement);
            token.RotateTo(replacement, now);
            session.RecordActivity(now);
            store.Add(replacement);
            return response;
        }, cancellationToken);
    }

    public async Task LogoutAsync(string value, CancellationToken cancellationToken)
    {
        if (!IsOpaqueToken(value))
        {
            return;
        }

        var digest = secrets.Digest(value);
        if (await store.FindOwnerAsync(digest, cancellationToken) is { } userId)
        {
            await store.WithAccountLockAsync<object>(userId, async _ =>
            {
                if (await store.FindTrackedAsync(userId, digest, cancellationToken) is { } pair)
                {
                    await store.RevokeAsync(userId, pair.Session.Id, clock.GetUtcNow().UtcDateTime,
                        "logout", cancellationToken);
                }
                return null;
            }, cancellationToken);
        }
    }

    public Task LogoutAllAsync(Guid userId, CancellationToken cancellationToken) =>
        store.WithAccountLockAsync<object>(userId, async _ =>
        {
            await store.RevokeAsync(userId, null, clock.GetUtcNow().UtcDateTime, "logout-all", cancellationToken);
            return null;
        }, cancellationToken);

    public Task LogoutBrowserAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken) =>
        store.WithAccountLockAsync<object>(userId, async _ =>
        {
            await store.RevokeAsync(userId, sessionId, clock.GetUtcNow().UtcDateTime, "logout-browser",
                cancellationToken);
            return null;
        }, cancellationToken);

    private TokenResponse Issue(UserSession session, DateTime now, out RefreshToken token)
    {
        var (value, digest) = secrets.Generate();
        token = new RefreshToken(session, digest, now);
        var access = accessTokens.Create(session.UserId, session.Id);
        return new TokenResponse(access.AccessToken, access.TokenType, access.ExpiresIn, value,
            (int)(session.ExpiresAt - now).TotalSeconds);
    }

    private static bool IsOpaqueToken(string value) =>
        value.Length == 43 && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
