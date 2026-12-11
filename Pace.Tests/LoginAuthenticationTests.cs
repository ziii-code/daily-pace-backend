using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Pace.Api.Authentication;
using Pace.Api.Controllers;
using Pace.Application.Accounts;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Security;

namespace Pace.Tests;

public sealed class LoginAuthenticationTests
{
    private const string Password = " test only spaced password ";

    [Fact]
    public async Task Password_change_throttle_is_bounded_concurrent_and_separate_from_login()
    {
        var clock = new MonotonicClock();
        var change = new PasswordChangeThrottle(clock);
        var login = new LoginThrottle(clock);
        var sameAccount = await Task.WhenAll(Enumerable.Range(0, 30)
            .Select(index => Task.Run(() => change.TryAcquire($"ip-{index}", "account"))));
        Assert.Equal(5, sameAccount.Count(allowed => allowed));
        var sameAddress = await Task.WhenAll(Enumerable.Range(0, 30)
            .Select(index => Task.Run(() => change.TryAcquire("shared-ip", $"account-{index}"))));
        Assert.Equal(20, sameAddress.Count(allowed => allowed));
        Assert.True(login.TryAcquire("shared-ip", "account"));
        clock.Advance();
        Assert.True(change.TryAcquire("shared-ip", "account"));
    }

    [Fact]
    public async Task Login_issues_a_minimal_token_and_me_uses_only_its_subject()
    {
        var first = Account("first", verified: true);
        var other = Account("other", verified: true);
        var store = new TestLoginStore(first, other);
        using var logs = new CapturingLogger();
        await using var api = await StartAsync(store, logs: logs);
        using var client = api.GetTestClient();
        var response = await Login(client, " FIRST@EXAMPLE.INVALID ", Password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var login = await response.Content.ReadFromJsonAsync<TokenResponse>();
        Assert.NotNull(login);
        Assert.Equal(900, login.ExpiresIn);
        Assert.Equal("Bearer", login.TokenType);
        Assert.Equal(43, login.RefreshToken.Length);
        Assert.Equal(30 * 86400, login.RefreshTokenExpiresIn);
        var jwt = new JsonWebToken(login.AccessToken);
        Assert.Equal(first.Id.ToString("D"), jwt.Subject);
        Assert.Equal("HS256", jwt.Alg);
        Assert.Equal("pace-test", jwt.Issuer);
        Assert.Equal("pace-test-api", Assert.Single(jwt.Audiences));
        Assert.True(Guid.TryParse(jwt.Id, out _));
        Assert.Equal(TimeSpan.FromMinutes(15), jwt.ValidTo - jwt.IssuedAt);
        Assert.DoesNotContain(jwt.Claims.Select(claim => claim.Type),
            type => type is not ("sub" or "sid" or "jti" or "iat" or "exp" or "nbf" or "iss" or "aud"));

        var profileResponse = await Me(client, login.AccessToken, $"?userId={other.Id}");
        Assert.Equal(HttpStatusCode.OK, profileResponse.StatusCode);
        var profile = await profileResponse.Content.ReadFromJsonAsync<AccountProfile>();
        Assert.Equal(first.Id, profile?.Id);
        var body = await profileResponse.Content.ReadAsStringAsync();
        Assert.False(body.Contains(other.Email) || body.Contains(first.PasswordHash) || body.Contains(login.AccessToken));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Me(client, null)).StatusCode);

        store.Disable(first.Id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Me(client, login.AccessToken)).StatusCode);
        Assert.NotEmpty(logs.Messages);
        if (logs.Messages.Any(line => line.Contains(Password) ||
            line.Contains(first.PasswordHash) || line.Contains(login.AccessToken) || line.Contains(login.RefreshToken)))
        {
            Assert.Fail("Authentication logs exposed sensitive data.");
        }
    }

    [Fact]
    public async Task Credential_rejections_are_generic_and_missing_fields_return_validation_errors()
    {
        var active = Account("active", verified: true);
        var unverified = Account("unverified", verified: false);
        var inactive = Account("inactive", verified: true);
        typeof(User).GetProperty(nameof(User.IsActive))!.SetValue(inactive, false);
        await using var api = await StartAsync(new TestLoginStore(active, unverified, inactive));
        using var client = api.GetTestClient();

        foreach (var (email, password) in new[]
        {
            (active.Email, Password.Trim()), ("unknown@example.invalid", Password),
            (unverified.Email, Password), (inactive.Email, Password)
        })
        {
            var response = await Login(client, email, password);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("Invalid email or password.", json.RootElement.GetProperty("title").GetString());
            Assert.False(json.RootElement.GetRawText().Contains(Password) ||
                json.RootElement.GetRawText().Contains(active.PasswordHash) ||
                json.RootElement.TryGetProperty("accessToken", out _));
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await Login(client, "", Password)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Login(client, active.Email, "")).StatusCode);
    }

    [Fact]
    public async Task Tokens_with_wrong_signature_issuer_audience_or_lifetime_are_rejected()
    {
        var user = Account("claims", verified: true);
        var settings = Settings();
        await using var api = await StartAsync(new TestLoginStore(user), settings);
        using var client = api.GetTestClient();
        var response = await Login(client, user.Email, Password);
        var valid = (await response.Content.ReadFromJsonAsync<TokenResponse>())!.AccessToken;
        var sid = Guid.Parse(new JsonWebToken(valid).GetClaim("sid").Value);
        Assert.Equal(HttpStatusCode.OK, (await Me(client, valid)).StatusCode);

        var signatureStart = valid.LastIndexOf('.') + 1;
        var tampered = valid[..signatureStart] + (valid[signatureStart] == 'A' ? 'B' : 'A') + valid[(signatureStart + 1)..];
        foreach (var token in new[]
        {
            tampered,
            Token(new Dictionary<string, string?>(settings) { ["Jwt:Issuer"] = "another-issuer" }, user.Id, sid),
            Token(new Dictionary<string, string?>(settings) { ["Jwt:Audience"] = "another-audience" }, user.Id, sid),
            Token(settings, user.Id, sid, new PastClock()),
            Token(settings, Guid.NewGuid(), sid),
            Token(settings, user.Id, Guid.NewGuid()),
            new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = settings["Jwt:Issuer"],
                Audience = settings["Jwt:Audience"],
                Expires = DateTime.UtcNow.AddMinutes(15),
                Claims = new Dictionary<string, object> { ["sub"] = user.Id.ToString("D") },
                SigningCredentials = new SigningCredentials(
                    new SymmetricSecurityKey(Convert.FromBase64String(settings["Jwt:SigningKey"]!)),
                    SecurityAlgorithms.HmacSha256)
            })
        })
        {
            var rejected = await Me(client, token);
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
            if ((await rejected.Content.ReadAsStringAsync()).Contains(token, StringComparison.Ordinal))
            {
                Assert.Fail("The rejection response exposed the token.");
            }
            Assert.DoesNotContain(rejected.Headers.WwwAuthenticate, header => header.Parameter is not null);
        }
    }

    [Fact]
    public async Task Throttle_limits_concurrent_attempts_per_account_and_per_address_and_resets()
    {
        var clock = new MonotonicClock();
        var throttle = new LoginThrottle(clock);
        var sameAccount = await Task.WhenAll(Enumerable.Range(0, 40)
            .Select(i => Task.Run(() => throttle.TryAcquire($"ip-{i}", "ACCOUNT"))));
        Assert.Equal(8, sameAccount.Count(allowed => allowed));
        var sameAddress = await Task.WhenAll(Enumerable.Range(0, 40)
            .Select(i => Task.Run(() => throttle.TryAcquire("shared", $"ACCOUNT-{i}"))));
        Assert.Equal(30, sameAddress.Count(allowed => allowed));
        clock.Advance();
        Assert.True(throttle.TryAcquire("shared", "ACCOUNT"));

        var user = Account("limited", verified: true);
        await using var api = await StartAsync(new TestLoginStore(user));
        using var client = api.GetTestClient();
        for (var attempt = 0; attempt < 8; attempt++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, user.Email, "wrong password")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await Login(client, user.Email.ToUpperInvariant(), Password)).StatusCode);
    }

    [Fact]
    public void Config_requires_a_distinct_strong_key_without_echoing_it()
    {
        var settings = Settings();
        settings["EmailVerification:HmacKey"] = settings["Jwt:SigningKey"];
        var shared = Assert.Throws<InvalidOperationException>(() => new JwtAccessTokenService(Config(settings), TimeProvider.System));
        if (shared.Message.Contains(settings["Jwt:SigningKey"]!, StringComparison.Ordinal))
        {
            Assert.Fail("The configuration error exposed the signing key.");
        }
        settings["Jwt:SigningKey"] = "weak-invalid-key";
        var weak = Assert.Throws<InvalidOperationException>(() => new JwtAccessTokenService(Config(settings), TimeProvider.System));
        Assert.DoesNotContain("weak-invalid-key", weak.Message);
        settings.Remove("Jwt:Issuer");
        Assert.Throws<InvalidOperationException>(() => new JwtAccessTokenService(Config(settings), TimeProvider.System));
    }

    private static async Task<WebApplication> StartAsync(TestLoginStore store,
        Dictionary<string, string?>? settings = null, CapturingLogger? logs = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(AccountSessionController).Assembly.GetName().Name
        });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (logs is not null)
        {
            builder.Logging.AddFilter<CapturingLogger>(category: null, LogLevel.Trace);
            builder.Logging.AddProvider(logs);
        }
        builder.Services.AddControllers().AddJsonOptions(options => options.AllowInputFormatterExceptionMessages = false);
        builder.Services.AddInfrastructure("Server=127.0.0.1;Database=unused");
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ILoginStore>(store);
        builder.Services.AddSingleton<ISessionStore>(store);
        builder.Services.AddPaceAuthentication(Config(settings ?? Settings()));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private static Task<HttpResponseMessage> Login(HttpClient client, string email, string password) =>
        client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = email, Password = password });

    private static async Task<HttpResponseMessage> Me(HttpClient client, string? token, string query = "")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me" + query);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return await client.SendAsync(request);
    }

    private static User Account(string name, bool verified)
    {
        var email = $"{name}@example.invalid";
        var user = new User(name, "Test", null, email, new PasswordHasher<string>().HashPassword(email, Password));
        if (verified)
        {
            user.VerifyEmail(DateTime.UtcNow);
        }
        return user;
    }

    private static Dictionary<string, string?> Settings() => new()
    {
        ["Jwt:Issuer"] = "pace-test",
        ["Jwt:Audience"] = "pace-test-api",
        ["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
    };

    private static IConfiguration Config(Dictionary<string, string?> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

    private static string Token(Dictionary<string, string?> settings, Guid id, Guid sid, TimeProvider? clock = null) =>
        new JwtAccessTokenService(Config(settings), clock ?? TimeProvider.System).Create(id, sid).AccessToken;

    private sealed class PastClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddMinutes(-16);
    }

    private sealed class CapturingLogger : ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Sink(Messages);
        public void Dispose() { }

        private sealed class Sink(System.Collections.Concurrent.ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => messages.Enqueue(formatter(state, exception) + exception);
        }
    }

    private sealed class MonotonicClock : TimeProvider
    {
        private long timestamp;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => timestamp;
        public void Advance() => timestamp += 60;
    }

    private sealed class TestLoginStore(params User[] accounts) : ILoginStore, ISessionStore
    {
        private Guid disabled;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, UserSession> sessions = new();

        public void Disable(Guid id) => disabled = id;

        public Task<User?> FindAsync(string email, CancellationToken cancellationToken) =>
            Task.FromResult(accounts.SingleOrDefault(user => user.NormalizedEmail == email));

        public Task<AccountProfile?> FindEligibleProfileAsync(Guid id, Guid sessionId, DateTime now,
            CancellationToken cancellationToken)
        {
            var user = accounts.SingleOrDefault(account => account.Id == id && id != disabled &&
                account.IsActive && account.IsEmailVerified);
            return Task.FromResult(user is null || !sessions.TryGetValue(sessionId, out var session) ||
                session.UserId != id || !session.IsActiveAt(now) ? null : new AccountProfile(user.Id, user.FirstName, user.LastName,
                user.Nickname, user.DisplayName, user.Email, user.IsEmailVerified));
        }

        public Task<T?> WithAccountLockAsync<T>(Guid userId, Func<User, Task<T?>> operation, CancellationToken cancellationToken)
            where T : class => operation(accounts.Single(user => user.Id == userId));

        public void Add(UserSession session) => sessions.TryAdd(session.Id, session);
        public void Add(RefreshToken token) { }
        public Task<Guid?> FindOwnerAsync(byte[] digest, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<(UserSession Session, RefreshToken Token)?> FindTrackedAsync(Guid userId, byte[] digest,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RevokeAsync(Guid userId, Guid? sessionId, DateTime now, string reason,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
