using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using Pace.Api.Authentication;
using Pace.Api.Controllers;
using Pace.Application.Accounts;
using Pace.Application.Expenses;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;

namespace Pace.Tests;

public sealed class MySqlBrowserSessionTests
{
    private const string Route = "/api/web-session";
    private const string Origin = "https://daily-pace.vercel.app";
    private const string FixturePassword = "fictional web session fixture";
    private const string CookieName = "__Host-daily-pace-session";

    [RegistrationMySqlFact]
    public async Task Browser_sessions_survive_tabs_and_restart_with_csrf_isolation_and_authoritative_revocation()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");
        var clock = new VerificationTestClock();
        var signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var emailSender = new BrowserTestEmailSender();
        await using var firstProcess = await StartAsync();
        await using var secondProcess = await StartAsync();
        using var client = firstProcess.GetTestClient();
        using var tab = secondProcess.GetTestClient();
        client.BaseAddress = tab.BaseAddress = new Uri("https://daily-pace.vercel.app");
        await using var scope = firstProcess.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var accounts = new List<RegistrationResponse>();

        try
        {
            var pending = await Register(verify: false);
            var challengeId = Guid.NewGuid();
            var protector = scope.ServiceProvider.GetRequiredService<IVerificationCodeProtector>();
            db.EmailVerificationCodes.Add(new EmailVerificationCode(challengeId, pending.Id,
                protector.Digest(pending.Id, challengeId, "123456"), clock.GetUtcNow().UtcDateTime, false));
            await db.SaveChangesAsync();
            await CheckOtpPrivacy("verify-email", pending.Email, "654321");
            using var verified = await client.PostAsJsonAsync("/api/auth/verify-email", new { pending.Email, code = "123456" });
            Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
            var owner = await Register();
            var stranger = await Register();
            using var anonymous = await Send(client, HttpMethod.Get, Route);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            using var crossLogin = await Send(client, HttpMethod.Post, Route, origin: "https://foreign.invalid", body: Credentials(owner));
            Assert.Equal(HttpStatusCode.Forbidden, crossLogin.StatusCode);
            using var missingOrigin = await Send(client, HttpMethod.Post, Route, body: Credentials(owner));
            Assert.Equal(HttpStatusCode.Forbidden, missingOrigin.StatusCode);
            using var insecureLogin = await Send(client, HttpMethod.Post, "http://daily-pace.vercel.app" + Route,
                origin: Origin, body: Credentials(owner));
            Assert.Equal(HttpStatusCode.Forbidden, insecureLogin.StatusCode);
            using var wrongPassword = await Send(client, HttpMethod.Post, Route, origin: Origin,
                body: new { owner.Email, password = "invalid fixture password" });
            Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);

            var first = await Login(owner);
            var other = await Login(stranger);
            var browserRows = await db.UserSessions.Where(row => row.UserId == owner.Id).AsNoTracking().ToListAsync();
            var browserRow = Assert.Single(browserRows);
            Assert.Equal(32, browserRow.BrowserCredentialHash!.Length);
            Assert.Equal(browserRow.ExpiresAt, first.Body.ExpiresAt.UtcDateTime);
            Assert.False(await db.RefreshTokens.AnyAsync(row => row.SessionId == browserRow.Id));

            clock.Advance(TimeSpan.FromMinutes(16));
            await Task.WhenAll(new[] { client, tab, tab }.Select(async browser =>
            {
                using var restored = await Send(browser, HttpMethod.Get, Route, first.Cookie);
                restored.EnsureSuccessStatusCode();
                Assert.Equal(first.Body, await restored.Content.ReadFromJsonAsync<BrowserSessionResponse>());
                Assert.False(restored.Headers.Contains("Set-Cookie"));
            }));
            using var badBearer = await Send(tab, HttpMethod.Get, "/api/auth/me", first.Cookie, authorization: "Bearer invalid");
            Assert.Equal(HttpStatusCode.Unauthorized, badBearer.StatusCode);
            using var mobile = await client.PostAsJsonAsync("/api/auth/login", Credentials(owner));
            mobile.EnsureSuccessStatusCode();
            var tokens = (await mobile.Content.ReadFromJsonAsync<TokenResponse>())!;
            Assert.False(mobile.Headers.Contains("Set-Cookie"));
            using var mobileRefresh = await client.PostAsJsonAsync("/api/auth/refresh", new { tokens.RefreshToken });
            mobileRefresh.EnsureSuccessStatusCode();
            var replacement = (await mobileRefresh.Content.ReadFromJsonAsync<TokenResponse>())!;

            using var dashboard = await Send(tab, HttpMethod.Get, "/api/dashboard/summary", first.Cookie);
            dashboard.EnsureSuccessStatusCode();
            var category = await db.FinancialCategories.AsNoTracking().FirstAsync(item => item.IsSystem && item.Type == FinancialCategory.Expense);
            const string Expenses = "/api/expenses";
            var input = new CreateExpenseRequest(Guid.NewGuid(), category.Id, 12m, "NGN",
                new DateOnly(2026, 12, 10), "cash", null, null);
            using var missing = await Send(client, HttpMethod.Post, Expenses, first.Cookie, Origin, body: input);
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
            using var foreign = await Send(client, HttpMethod.Post, Expenses, first.Cookie, "https://foreign.invalid", first.Body.CsrfToken, input);
            Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
            using var foreignCsrf = await Send(client, HttpMethod.Post, Expenses, first.Cookie, Origin, other.Body.CsrfToken, input);
            Assert.Equal(HttpStatusCode.Forbidden, foreignCsrf.StatusCode);
            using var created = await Send(tab, HttpMethod.Post, Expenses, first.Cookie, Origin, first.Body.CsrfToken, input);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var expense = (await created.Content.ReadFromJsonAsync<ExpenseResponse>())!;
            using var foreignRead = await Send(client, HttpMethod.Get, $"{Expenses}/{expense.Id}", other.Cookie);
            Assert.Equal(HttpStatusCode.NotFound, foreignRead.StatusCode);

            using var deniedLogout = await Send(client, HttpMethod.Delete, Route, first.Cookie, Origin);
            Assert.Equal(HttpStatusCode.Forbidden, deniedLogout.StatusCode);
            using var logout = await Send(client, HttpMethod.Delete, Route, first.Cookie, Origin, first.Body.CsrfToken);
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
            Assert.Contains("expires=", Assert.Single(logout.Headers.GetValues("Set-Cookie")), StringComparison.OrdinalIgnoreCase);
            using var replay = await Send(tab, HttpMethod.Get, Route, first.Cookie);
            Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
            using var repeat = await Send(client, HttpMethod.Delete, Route, first.Cookie, Origin);
            Assert.Equal(HttpStatusCode.NoContent, repeat.StatusCode);
            using var mobileStillActive = await Send(client, HttpMethod.Get, "/api/auth/me", authorization: "Bearer " + replacement.AccessToken);
            mobileStillActive.EnsureSuccessStatusCode();

            var again = await Login(owner);
            using var logoutAll = await Send(client, HttpMethod.Post, "/api/auth/logout-all", authorization: "Bearer " + replacement.AccessToken);
            Assert.Equal(HttpStatusCode.NoContent, logoutAll.StatusCode);
            using var revoked = await Send(tab, HttpMethod.Get, Route, again.Cookie);
            Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
            var beforePasswordChange = await Login(owner);
            using var passwordChange = await Send(client, HttpMethod.Post, "/api/auth/change-password",
                beforePasswordChange.Cookie, Origin, beforePasswordChange.Body.CsrfToken,
                new { currentPassword = FixturePassword, newPassword = "replacement fixture password", confirmPassword = "replacement fixture password" });
            Assert.Equal(HttpStatusCode.NoContent, passwordChange.StatusCode);
            using var afterPasswordChange = await Send(tab, HttpMethod.Get, Route, beforePasswordChange.Cookie);
            Assert.Equal(HttpStatusCode.Unauthorized, afterPasswordChange.StatusCode);
            var beforePasswordReset = await Login(owner, "replacement fixture password");
            await using (var recoveryScope = firstProcess.Services.CreateAsyncScope())
            {
                var recovery = recoveryScope.ServiceProvider.GetRequiredService<PasswordResetService>();
                await recovery.IssueAsync(owner.Email, default);
                await CheckOtpPrivacy("verify-reset-code", owner.Email, emailSender.Code == "654321" ? "123456" : "654321");
                var grant = await recovery.VerifyAsync(owner.Email, emailSender.Code!, default);
                Assert.NotNull(grant);
                Assert.True(await recovery.ResetAsync(grant.ResetToken, "recovered fixture password", default));
            }
            using var afterPasswordReset = await Send(tab, HttpMethod.Get, Route, beforePasswordReset.Cookie);
            Assert.Equal(HttpStatusCode.Unauthorized, afterPasswordReset.StatusCode);
            using var unaffected = await Send(client, HttpMethod.Get, Route, other.Cookie);
            unaffected.EnsureSuccessStatusCode();

            clock.Advance(other.Body.ExpiresAt - clock.GetUtcNow());
            using var expired = await Send(tab, HttpMethod.Get, Route, other.Cookie);
            Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        }
        finally
        {
            foreach (var account in accounts)
            {
                await db.Expenses.Where(row => row.UserId == account.Id).ExecuteDeleteAsync();
                await db.Users.Where(row => row.Id == account.Id).ExecuteDeleteAsync();
            }
        }

        async Task<(string Cookie, BrowserSessionResponse Body)> Login(RegistrationResponse account, string password = FixturePassword)
        {
            using var response = await Send(client, HttpMethod.Post, Route, origin: Origin, body: new { account.Email, password });
            response.EnsureSuccessStatusCode();
            Assert.True(response.Headers.CacheControl!.Private && response.Headers.CacheControl.NoStore);
            var header = Assert.Single(response.Headers.GetValues("Set-Cookie"));
            Assert.StartsWith(CookieName + "=", header);
            foreach (var flag in new[] { "secure", "httponly", "samesite=lax", "path=/", "expires=" })
                Assert.Contains(flag, header, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("domain=", header, StringComparison.OrdinalIgnoreCase);
            var payload = await response.Content.ReadAsStringAsync();
            using var json = JsonDocument.Parse(payload);
            Assert.Equal(new[] { "profile", "csrfToken", "expiresAt" }, json.RootElement.EnumerateObject().Select(item => item.Name));
            var cookie = header.Split(';')[0];
            Assert.DoesNotContain(cookie[(cookie.IndexOf('=') + 1)..], payload, StringComparison.Ordinal);
            return (cookie, (await response.Content.ReadFromJsonAsync<BrowserSessionResponse>())!);
        }

        async Task CheckOtpPrivacy(string route, string known, string code)
        {
            string? expected = null;
            foreach (var email in new[] { known, "unknown@example.invalid" })
            {
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                using var response = await client.PostAsJsonAsync("/api/auth/" + route, new { email, code });
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                Assert.True(elapsed.ElapsedMilliseconds >= 190);
                Assert.True(response.Headers.CacheControl?.NoStore);
                var body = await response.Content.ReadAsStringAsync();
                using var json = JsonDocument.Parse(body);
                var errors = json.RootElement.GetProperty("errors").GetRawText();
                expected ??= errors;
                Assert.Equal(expected, errors);
                Assert.DoesNotContain(email, body);
                Assert.DoesNotContain(code, errors);
            }
        }

        async Task<RegistrationResponse> Register(bool verify = true)
        {
            var registered = await scope.ServiceProvider.GetRequiredService<RegistrationService>().RegisterAsync(new()
            {
                Email = $"browser-fixture-{Guid.NewGuid():N}@example.invalid", FirstName = "Rowan", LastName = "Fable",
                Password = FixturePassword, ConfirmPassword = FixturePassword
            });
            var profile = registered.Account!;
            accounts.Add(profile);
            if (verify) (await db.Users.SingleAsync(row => row.Id == profile.Id)).VerifyEmail(clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync();
            return profile;
        }

        async Task<WebApplication> StartAsync()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ApplicationName = typeof(WebSessionController).Assembly.GetName().Name
            });
            builder.WebHost.UseTestServer();
            builder.Configuration["Jwt:SigningKey"] = signingKey;
            builder.Configuration["Jwt:Issuer"] = "browser-fixture";
            builder.Configuration["Jwt:Audience"] = "browser-fixture-api";
            builder.Configuration["EmailVerification:HmacKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            builder.Configuration["EmailVerification:Provider"] = "Smtp";
            builder.Services.AddControllers();
            builder.Services.AddInfrastructure(connection.ConnectionString);
            builder.Services.AddEmailVerification(builder.Configuration, development: true);
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Services.AddScoped<RegistrationService>();
            builder.Services.AddSingleton<IEmailIntake, TestEmailIntake>();
            builder.Services.AddSingleton<Pace.Api.Hosting.EmailThrottle>();
            builder.Services.AddSingleton<IPasswordRecoveryEmailSender>(emailSender);
            builder.Services.AddPaceAuthentication(builder.Configuration);
            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();
            return app;
        }
    }

    private static object Credentials(RegistrationResponse account) => new { account.Email, password = FixturePassword };

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path,
        string? cookie = null, string? origin = null, string? csrf = null, object? body = null, string? authorization = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (cookie is not null)
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        if (origin is not null)
            request.Headers.TryAddWithoutValidation("Origin", origin);
        if (csrf is not null)
            request.Headers.TryAddWithoutValidation("X-CSRF-Token", csrf);
        if (authorization is not null)
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private sealed class BrowserTestEmailSender : IPasswordRecoveryEmailSender
    {
        public string? Code { get; private set; }

        public Task<bool> SendResetCodeAsync(string email, string displayName, string code, CancellationToken cancellationToken)
        {
            Code = code;
            return Task.FromResult(true);
        }

        public Task<bool> SendPasswordChangedAsync(string email, string displayName, CancellationToken cancellationToken) =>
            Task.FromResult(true);
    }
}
