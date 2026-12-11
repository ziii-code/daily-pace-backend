using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using MySql.Data.MySqlClient;
using Pace.Application.Accounts;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;
using Pace.Infrastructure.Security;

namespace Pace.Tests;

public sealed class MySqlSessionTests
{
    [RegistrationMySqlFact]
    public Task Rotation_after_access_expiry_preserves_the_session_deadline_and_detects_replay() =>
        RunAsync(async (fixture, user, other) =>
        {
            var first = await fixture.Start(user);
            var independent = await fixture.Start(user);
            var unrelated = await fixture.Start(other);
            Assert.NotEqual(SessionId(first), SessionId(independent));
            Assert.Equal(30 * 86400, first.RefreshTokenExpiresIn);
            fixture.Clock.Advance(TimeSpan.FromMinutes(16));
            Assert.True(new JsonWebToken(first.AccessToken).ValidTo < fixture.Clock.GetUtcNow().UtcDateTime);
            var replacement = await fixture.Refresh(first);
            Assert.NotNull(replacement);
            Assert.Equal(SessionId(first), SessionId(replacement));
            Assert.True(first.RefreshToken != replacement.RefreshToken);
            Assert.Equal(30 * 86400 - 16 * 60, replacement.RefreshTokenExpiresIn);
            var sessionId = SessionId(first);
            var records = await fixture.Database.RefreshTokens.AsNoTracking()
                .Where(token => token.SessionId == sessionId).ToListAsync();
            var consumed = Assert.Single(records, token => token.ConsumedAt is not null);
            var current = Assert.Single(records, token => token.ConsumedAt is null);
            Assert.Equal(current.Id, consumed.ReplacedByTokenId);
            Assert.True(current.TokenHash.SequenceEqual(SHA256.HashData(Encoding.ASCII.GetBytes(replacement.RefreshToken))));
            Assert.Null(await fixture.Profile(other, replacement));
            Assert.Null(await fixture.Refresh(first));
            Assert.Equal(2, await fixture.Database.RefreshTokens.CountAsync(
                token => token.SessionId == sessionId && token.RevokedAt != null));
            Assert.Null(await fixture.Profile(user, replacement));
            Assert.Null(await fixture.Refresh(replacement));
            Assert.NotNull(await fixture.Profile(user, independent));
            Assert.NotNull(await fixture.Profile(other, unrelated));

            await fixture.Logout(independent);
            await fixture.Logout(independent);
            Assert.Null(await fixture.Profile(user, independent));
            Assert.NotNull(await fixture.Profile(other, unrelated));
            fixture.Clock.Advance(TimeSpan.FromDays(30));
            Assert.Null(await fixture.Profile(other, unrelated));
            Assert.Null(await fixture.Refresh(unrelated));
        });

    [RegistrationMySqlFact]
    public Task Concurrent_refresh_and_logout_are_serialized_and_logout_all_is_owner_scoped() =>
        RunAsync(async (fixture, user, other) =>
        {
            var first = await fixture.Start(user);
            var replay = await Task.WhenAll(fixture.Refresh(first), fixture.Refresh(first));
            var replacement = Assert.Single(replay.OfType<TokenResponse>());
            Assert.Null(await fixture.Profile(user, replacement));

            var second = await fixture.Start(user);
            var otherDevice = await fixture.Start(user);
            var unrelated = await fixture.Start(other);
            var refresh = fixture.Refresh(second);
            await Task.WhenAll(refresh, fixture.Logout(second));
            Assert.Null(await fixture.Profile(user, second));
            if (await refresh is { } rotated)
            {
                Assert.Null(await fixture.Profile(user, rotated));
                Assert.Null(await fixture.Refresh(rotated));
            }
            Assert.NotNull(await fixture.Profile(user, otherDevice));

            await fixture.Use(async service =>
            {
                await service.LogoutAllAsync(user.Id, default);
                return true;
            });
            Assert.Null(await fixture.Profile(user, otherDevice));
            Assert.Null(await fixture.Refresh(otherDevice));
            Assert.NotNull(await fixture.Profile(other, unrelated));
        });

    [RegistrationMySqlFact]
    public Task Failed_issuance_rolls_back_and_inactive_accounts_cannot_refresh() =>
        RunAsync(async (fixture, user, _) =>
        {
            fixture.Tokens.Fail = true;
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Start(user));
            Assert.False(await fixture.Database.UserSessions.AnyAsync(session => session.UserId == user.Id));
            fixture.Tokens.Fail = false;
            var first = await fixture.Start(user);
            var sessionId = SessionId(first);
            fixture.Secrets.DuplicateDigest = await fixture.Database.RefreshTokens.Where(token => token.SessionId == sessionId)
                .Select(token => token.TokenHash).SingleAsync();
            await Assert.ThrowsAsync<DbUpdateException>(() => fixture.Refresh(first));
            fixture.Secrets.DuplicateDigest = null;
            Assert.Equal(1, await fixture.Database.RefreshTokens.CountAsync(
                token => token.SessionId == sessionId && token.ConsumedAt == null));
            fixture.Tokens.Fail = true;
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Refresh(first));
            fixture.Tokens.Fail = false;
            var replacement = await fixture.Refresh(first);
            Assert.NotNull(replacement);
            await fixture.Database.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE Users SET IsActive = 0 WHERE Id = {user.Id}");
            Assert.Null(await fixture.Refresh(replacement));
            Assert.Null(await fixture.Profile(user, replacement));
            Assert.Null(await fixture.Refresh(new TokenResponse("", "", 0, new string('A', 43), 0)));
        });

    private static async Task RunAsync(Func<Fixture, User, User, Task> test)
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");
        var clock = new VerificationTestClock();
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["Jwt:Issuer"] = "session-tests",
            ["Jwt:Audience"] = "session-test-api"
        }).Build();
        var tokens = new TestTokens(new JwtAccessTokenService(settings, clock));
        var secrets = new TestSecrets();
        var services = new ServiceCollection();
        services.AddInfrastructure(connection.ConnectionString);
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IAccessTokenService>(tokens);
        services.AddSingleton<IRefreshTokenSecrets>(secrets);
        services.AddScoped<SessionService>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var user = NewUser();
        var other = NewUser();
        try
        {
            database.Users.AddRange(user, other);
            await database.SaveChangesAsync();
            await test(new Fixture(provider, database, clock, tokens, secrets), user, other);
        }
        finally
        {
            await database.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM Users WHERE Id IN ({user.Id}, {other.Id})");
        }

        User NewUser()
        {
            var user = new User("Session", "Test", null, $"session-{Guid.NewGuid():N}@example.invalid", "test-hash");
            user.VerifyEmail(clock.GetUtcNow().UtcDateTime);
            return user;
        }
    }

    private static Guid SessionId(TokenResponse response) => Guid.Parse(new JsonWebToken(response.AccessToken).GetClaim("sid").Value);

    private sealed class Fixture(IServiceProvider provider, PaceDbContext database, VerificationTestClock clock,
        TestTokens tokens, TestSecrets secrets)
    {
        public PaceDbContext Database => database;
        public VerificationTestClock Clock => clock;
        public TestTokens Tokens => tokens;
        public TestSecrets Secrets => secrets;

        public async Task<TokenResponse> Start(User user) =>
            (await Use(service => service.StartAsync(user.Id, user.PasswordHash, null, default)))!;

        public Task<TokenResponse?> Refresh(TokenResponse response) =>
            Use(service => service.RefreshAsync(response.RefreshToken, default));

        public Task Logout(TokenResponse response) => Use(async service =>
        {
            await service.LogoutAsync(response.RefreshToken, default);
            return true;
        });

        public async Task<AccountProfile?> Profile(User user, TokenResponse response)
        {
            await using var scope = provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ISessionStore>().FindEligibleProfileAsync(
                user.Id, SessionId(response), clock.GetUtcNow().UtcDateTime, default);
        }

        public async Task<T> Use<T>(Func<SessionService, Task<T>> operation)
        {
            await using var scope = provider.CreateAsyncScope();
            return await operation(scope.ServiceProvider.GetRequiredService<SessionService>());
        }
    }

    private sealed class TestTokens(JwtAccessTokenService tokens) : IAccessTokenService
    {
        public bool Fail { get; set; }

        public LoginResponse Create(Guid userId, Guid sessionId) => Fail
            ? throw new InvalidOperationException("Simulated token issuance failure.")
            : tokens.Create(userId, sessionId);
    }

    private sealed class TestSecrets : IRefreshTokenSecrets
    {
        public byte[]? DuplicateDigest { get; set; }

        public (string Value, byte[] Digest) Generate()
        {
            var value = Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
            return (value, DuplicateDigest ?? Digest(value));
        }

        public byte[] Digest(string value) => SHA256.HashData(Encoding.ASCII.GetBytes(value));
    }
}
