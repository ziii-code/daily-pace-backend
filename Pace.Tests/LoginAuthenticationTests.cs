using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Pace.Api;
using Pace.Api.Authentication;
using Pace.Api.Controllers;
using Pace.Api.Hosting;
using Pace.Application.Accounts;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Security;

namespace Pace.Tests;

public sealed partial class LoginAuthenticationTests
{
    private const string Password = " test only spaced password ";

    [Fact]
    public async Task Authenticated_global_budget_is_shared_across_sessions_and_isolated_between_users()
    {
        var first = Account("first-budget", verified: true);
        var second = Account("second-budget", verified: true);
        await using var app = await StartAsync(new TestLoginStore(first, second), railway: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("http://api.dailypace.com.ng");
        async Task<string> SignIn(User user)
        {
            using var response = await Login(client, user.Email, Password);
            return (await response.Content.ReadFromJsonAsync<TokenResponse>())!.AccessToken;
        }

        var token = await SignIn(first);
        var another = await SignIn(first);
        var separate = await SignIn(second);
        for (var i = 0; i < 90; i++)
        {
            using var allowed = await Me(client, i % 2 == 0 ? token : another);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }
        using var blocked = await Me(client, another);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.NotNull(blocked.Headers.RetryAfter);
        using var independent = await Me(client, separate);
        Assert.Equal(HttpStatusCode.OK, independent.StatusCode);
    }

    [Fact]
    public async Task Rejected_login_attempts_do_not_spend_the_remaining_shared_login_budget()
    {
        var user = Account("legitimate", verified: true);
        await using var app = await StartAsync(new TestLoginStore(user), railway: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("http://api.dailypace.com.ng");
        for (var i = 0; i < 35; i++)
        {
            using var response = await Login(client, "unknown@example.invalid", "wrong password");
            Assert.Equal(i < 8 ? HttpStatusCode.Unauthorized : HttpStatusCode.TooManyRequests, response.StatusCode);
            if (i >= 8) Assert.InRange(response.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
        }
        using var success = await Login(client, user.Email, Password);
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
    }

    [Theory]
    [InlineData("forgot-password", "resend-verification")]
    [InlineData("resend-verification", "forgot-password")]
    public async Task Email_budgets_ignore_forwarded_headers_and_isolate_targets_and_endpoints(string path, string other)
    {
        using var logs = new CapturingLogger();
        await using var app = await StartAsync(new TestLoginStore(), logs: logs, railway: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("http://api.dailypace.com.ng");
        for (var i = 0; i < 75; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/" + path);
            request.Headers.Add("X-Forwarded-For", $"192.0.2.{i}");
            request.Headers.Add("X-Real-IP", $"192.0.2.{i}");
            request.Content = JsonContent.Create(new { email = i % 2 == 0 ? "private@example.invalid" : "PRIVATE@example.invalid" });
            using var response = await client.SendAsync(request);
            Assert.Equal(i < 8 ? HttpStatusCode.Accepted : HttpStatusCode.TooManyRequests, response.StatusCode);
            if (i >= 8) Assert.InRange(response.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
        }
        using var separate = await client.PostAsJsonAsync("/api/auth/" + path, new { email = "other@example.invalid" });
        using var independent = await client.PostAsJsonAsync("/api/auth/" + other, new { email = "private@example.invalid" });
        Assert.Equal(HttpStatusCode.Accepted, separate.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, independent.StatusCode);
        Assert.Contains("Request budget exhausted: email", logs.Messages);
        Assert.DoesNotContain(logs.Messages, message => message.Contains("private@example.invalid", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Saturated_email_queues_return_generic_retryable_errors()
    {
        var known = Account("private", verified: true);
        var store = new TestLoginStore(known);
        using var logs = new CapturingLogger();
        await using var app = await StartAsync(store, logs: logs, railway: true);
        var intake = app.Services.GetRequiredService<IEmailIntake>();
        for (var i = 0; i < 128; i++)
        {
            Assert.True(await intake.EnqueueAsync(EmailPurpose.Recovery, "queued@example.invalid", default));
            Assert.True(await intake.EnqueueAsync(EmailPurpose.Verification, "queued@example.invalid", default));
        }
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("http://api.dailypace.com.ng");
        foreach (var route in new[] { "forgot-password", "resend-verification" })
        {
            string? firstTitle = null;
            foreach (var email in new[] { known.Email, "unknown@example.invalid" })
            {
                using var response = await client.PostAsJsonAsync("/api/auth/" + route, new { email });
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                Assert.Equal(TimeSpan.FromMinutes(1), response.Headers.RetryAfter?.Delta);
                var body = await response.Content.ReadAsStringAsync();
                Assert.DoesNotContain(email, body);
                using var json = System.Text.Json.JsonDocument.Parse(body);
                var title = json.RootElement.GetProperty("title").GetString();
                firstTitle ??= title;
                Assert.Equal(firstTitle, title);
            }
        }
        Assert.Equal(0, store.EmailLookups);
        var events = logs.Messages.Where(m => m.StartsWith("Request budget exhausted:", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, events.Count);
        Assert.All(events, m => Assert.True(m is "Request budget exhausted: reset-queue" or
            "Request budget exhausted: verification-queue"));
    }

    [Fact]
    public void Credential_windows_use_remaining_time_and_release_capacity_without_charging_denied_keys()
    {
        var clock = new MonotonicClock();
        var throttle = new LoginThrottle(clock);
        for (var i = 0; i < 8192; i++)
            Assert.True(throttle.TryAcquire($"ip-{i}", $"user-{i}"));
        clock.Advance(47);
        for (var i = 0; i < 10; i++)
        {
            Assert.False(throttle.TryAcquire("new-address", "new-user", out var retry));
            Assert.Equal(13, retry);
        }
        for (var i = 0; i < 8; i++)
            Assert.True(throttle.TryAcquire("ip-1", "new-user"));
        clock.Advance(13);
        Assert.False(throttle.TryAcquire("new-address", "new-user", out var remaining));
        Assert.Equal(47, remaining);
        Assert.True(throttle.TryAcquire("new-address", "another-user"));
        clock.Advance(47);
        Assert.True(throttle.TryAcquire("new-address", "new-user"));
    }

    [Theory]
    [InlineData("https://dailypace.com.ng")]
    [InlineData("https://daily-pace.vercel.app")]
    public async Task Browser_session_requires_exact_origin_and_matching_csrf(string origin)
    {
        var account = Account("browser", verified: true);
        await using var app = await StartAsync(new TestLoginStore(account), railway: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("http://api.dailypace.com.ng");
        const string route = "/api/web-session";
        const string foreign = "https://dailypace.com.ng.evil.invalid";
        client.DefaultRequestHeaders.Add("Origin", foreign);
        var body = new LoginRequest { Email = account.Email, Password = Password };
        using var denied = await client.PostAsJsonAsync(route, body);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        client.DefaultRequestHeaders.Clear();
        client.DefaultRequestHeaders.Add("Origin", origin);
        using var login = await client.PostAsJsonAsync(route, body);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var csrf = (await login.Content.ReadFromJsonAsync<BrowserSessionResponse>())!.CsrfToken;
        client.DefaultRequestHeaders.Clear();
        client.DefaultRequestHeaders.Add("Cookie", login.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
        await Logout(foreign, csrf, HttpStatusCode.Forbidden);
        await Logout(origin, null, HttpStatusCode.Forbidden);
        await Logout(origin, BrowserSessionSecrets.Create(), HttpStatusCode.Forbidden);
        await Logout(origin, csrf, HttpStatusCode.NoContent);

        async Task Logout(string source, string? token, HttpStatusCode expected)
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, route);
            request.Headers.Add("Origin", source);
            if (token != null) request.Headers.Add("X-CSRF-Token", token);
            using var response = await client.SendAsync(request);
            Assert.Equal(expected, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("api.dailypace.com.ng")]
    [InlineData("daily-pace-backend-production.up.railway.app")]
    public async Task Railway_transport_keeps_host_and_authentication_checks_independent_of_forwarded_headers(string host)
    {
        var account = Account("railway-auth", verified: true);
        var store = new TestLoginStore(account);
        await using var app = await StartAsync(store, railway: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri($"http://{host}");
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        client.DefaultRequestHeaders.Add("X-Real-IP", "203.0.113.31");
        client.DefaultRequestHeaders.Add("X-Forwarded-Host", "daily-pace-backend-production.up.railway.app");

        using var wrongHost = await client.GetAsync("http://unknown.example.invalid/api/auth/me");
        Assert.Equal(HttpStatusCode.BadRequest, wrongHost.StatusCode);
        using var healthHost = await client.GetAsync("http://healthcheck.railway.app/api/auth/me");
        Assert.Equal(HttpStatusCode.BadRequest, healthHost.StatusCode);
        using var invalidProbe = await client.PostAsync("http://healthcheck.railway.app/health/live", null);
        Assert.Equal(HttpStatusCode.BadRequest, invalidProbe.StatusCode);
        using var denied = await Me(client, null);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        using var login = await Login(client, account.Email, Password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.True(login.Headers.Contains("Strict-Transport-Security"));
        var token = (await login.Content.ReadFromJsonAsync<TokenResponse>())!.AccessToken;
        using var allowed = await Me(client, token);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        store.Disable(account.Id);
        using var disabled = await Me(client, token);
        Assert.Equal(HttpStatusCode.Unauthorized, disabled.StatusCode);
    }

    [Fact]
    public async Task Changing_spoofed_addresses_never_resets_anonymous_or_global_budgets()
    {
        await using var app = await StartAsync(new TestLoginStore(), railway: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("http://daily-pace-backend-production.up.railway.app");
        for (var index = 0; index < 121; index++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, index < 31 ? "/limited" : "/unpartitioned");
            request.Headers.Add("X-Real-IP", $"203.0.113.{index + 1}");
            request.Headers.Add("X-Forwarded-For", $"198.51.100.{index + 1}");
            request.Headers.Add("Forwarded", $"for=192.0.2.{index + 1};proto=https");
            using var response = await client.SendAsync(request);
            Assert.Equal(index is 30 or 120 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK, response.StatusCode);
            if (index == 0)
            {
                Assert.Equal("http", await response.Content.ReadFromJsonAsync<string>());
            }
        }
        using var health = await client.GetAsync("http://healthcheck.railway.app/health/live");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task Railway_authenticated_budget_is_shared_by_sessions_but_separate_between_accounts()
    {
        var first = Account("railway-first", verified: true);
        var second = Account("railway-second", verified: true);
        await using var app = await StartAsync(new TestLoginStore(first, second), railway: true);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("http://daily-pace-backend-production.up.railway.app");
        async Task<string> SignIn(User user)
        {
            using var response = await Login(client, user.Email, Password);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<TokenResponse>())!.AccessToken;
        }
        var primary = await SignIn(first);
        var anotherSession = await SignIn(first);
        var otherAccount = await SignIn(second);
        foreach (var token in new[] { primary, anotherSession })
        {
            for (var index = 0; index < 3; index++)
            {
                using var response = await AccountRequest(token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }
        }
        using var limited = await AccountRequest(anotherSession);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
        using var separate = await AccountRequest(otherAccount);
        Assert.Equal(HttpStatusCode.OK, separate.StatusCode);

        async Task<HttpResponseMessage> AccountRequest(string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/account-limited");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await client.SendAsync(request);
        }
    }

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
        Dictionary<string, string?>? settings = null, CapturingLogger? logs = null, bool railway = false,
        string? counterConnection = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(AccountSessionController).Assembly.GetName().Name,
            EnvironmentName = railway ? "RemoteDevelopment" : null
        });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (logs is not null)
        {
            builder.Logging.AddFilter<CapturingLogger>(category: null, LogLevel.Trace);
            builder.Logging.AddProvider(logs);
        }
        builder.Services.AddControllers().AddJsonOptions(options => options.AllowInputFormatterExceptionMessages = false);
        builder.Services.AddInfrastructure(counterConnection ?? "Server=127.0.0.1;Database=unused");
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ILoginStore>(store);
        builder.Services.AddSingleton<ISessionStore>(store);
        builder.Services.AddSingleton<IBrowserSessionStore>(store);
        builder.Services.AddPaceAuthentication(Config(settings ?? Settings()));
        if (counterConnection != null)
            builder.Services.AddPersistentCredentialCounters(Config(settings!));
        if (railway)
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RailwayIngress:Enabled"] = "true", ["PORT"] = "8080",
                ["RAILWAY_PUBLIC_DOMAIN"] = "api.dailypace.com.ng",
                ["RAILWAY_SERVICE_ID"] = Guid.NewGuid().ToString(),
                ["RAILWAY_ENVIRONMENT_ID"] = Guid.NewGuid().ToString(),
                ["AllowedHosts"] = "api.dailypace.com.ng;daily-pace-backend-production.up.railway.app;healthcheck.railway.app"
            });
            Assert.True(RailwayIngress.Configure(builder));
            builder.Services.AddDeploymentHosting(builder.Configuration, builder.Environment);
            builder.Services.AddPaceRateLimiting(true);
            builder.Services.AddEmailVerification(new ConfigurationBuilder().Build(), false);
            builder.Services.AddScoped<RegistrationService>();
            builder.Services.AddSingleton<IEmailIntake, TestEmailIntake>();
        }
        var app = builder.Build();
        if (railway)
        {
            RailwayIngress.UseRailwayTransport(app);
            app.UseRouting();
            app.UseCors(DeploymentHosting.CorsPolicy);
            RailwayIngress.UseRailwayRequestBudget(app);
        }
        app.UseAuthentication();
        app.UseAuthorization();
        if (railway)
        {
            app.UseRateLimiter();
            app.MapDeploymentHealth();
            app.MapGet("/limited", (HttpContext context) => Results.Ok(context.Request.Scheme))
                .RequireRateLimiting("email-verification").AllowAnonymous();
            app.MapGet("/unpartitioned", () => Results.Ok()).AllowAnonymous();
            app.MapGet("/account-limited", () => Results.Ok())
                .RequireAuthorization().RequireRateLimiting("profile-picture");
        }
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
        public void Advance(int seconds = 60) => timestamp += seconds;
    }

    private sealed class TestLoginStore(params User[] accounts) : ILoginStore, ISessionStore, IBrowserSessionStore
    {
        private Guid disabled;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, UserSession> sessions = new();

        public async Task<BrowserSessionIdentity?> FindAsync(byte[] digest, DateTime now, CancellationToken cancellationToken)
        {
            var session = sessions.Values.SingleOrDefault(s => s.BrowserCredentialHash?.SequenceEqual(digest) == true);
            if (session is null) return null;
            var profile = await FindEligibleProfileAsync(session.UserId, session.Id, now, cancellationToken);
            return profile is null ? null : new BrowserSessionIdentity(session.Id, profile, session.ExpiresAt);
        }

        public void Disable(Guid id) => disabled = id;

        private int emailLookups;
        public int EmailLookups => emailLookups;

        public Task<User?> FindAsync(string email, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref emailLookups);
            return Task.FromResult(accounts.SingleOrDefault(user => user.NormalizedEmail == email));
        }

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
            CancellationToken cancellationToken)
        {
            if (sessionId is { } id && sessions.TryGetValue(id, out var session) && session.UserId == userId)
                sessions.TryRemove(id, out _);
            return Task.CompletedTask;
        }
    }
}
