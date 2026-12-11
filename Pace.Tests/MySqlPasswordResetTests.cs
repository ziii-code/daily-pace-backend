using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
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

public sealed class MySqlPasswordResetTests
{
    private const string OldPassword = " original test password ";
    private const string NewPassword = " replacement test password ";
    private const string ChangedPassword = " changed test password ";

    [RegistrationMySqlFact]
    public Task Password_change_invalidates_an_unused_recovery_challenge() =>
        RunAsync(async fixture =>
        {
            var preferences = new UserPreferences(fixture.User.Id, fixture.Clock.GetUtcNow().UtcDateTime);
            preferences.SetNotifications(preferences.GetNotifications() with
            {
                NotificationsEnabled = false, PersonalRemindersEnabled = false
            }, fixture.Clock.GetUtcNow().UtcDateTime);
            fixture.Database.UserPreferences.Add(preferences);
            await fixture.Database.SaveChangesAsync();
            var savedPreferences = await fixture.Database.UserPreferences.AsNoTracking()
                .SingleAsync(item => item.UserId == fixture.User.Id);
            Assert.False(savedPreferences.NotificationsEnabled);
            Assert.False(savedPreferences.PersonalRemindersEnabled);
            var session = await fixture.Login(fixture.User, OldPassword);
            Assert.NotNull(session);
            await fixture.Issue(fixture.User.Email);
            var code = Assert.Single(fixture.Mail.Codes);
            Assert.Equal(PasswordChangeResult.Changed, await fixture.Change(session));
            Assert.Equal(1, fixture.Mail.NotificationAttempts);
            Assert.Null(await fixture.Verify(code));
            var stored = await fixture.Database.PasswordResetChallenges.AsNoTracking()
                .SingleAsync(item => item.UserId == fixture.User.Id);
            Assert.Null(stored.CodeUsedAt);
            Assert.NotNull(stored.InvalidatedAt);
        });

    [RegistrationMySqlFact]
    public Task Password_change_revokes_only_owners_sessions_and_invalidates_recovery() =>
        RunAsync(async fixture =>
        {
            var first = await fixture.Login(fixture.User, OldPassword);
            var second = await fixture.Login(fixture.User, OldPassword);
            var unrelated = await fixture.Login(fixture.Other, OldPassword);
            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.NotNull(unrelated);

            await fixture.Issue(fixture.User.Email);
            var code = Assert.Single(fixture.Mail.Codes);
            var grant = await fixture.Verify(code);
            Assert.NotNull(grant);
            Assert.Equal(PasswordChangeResult.IncorrectPassword,
                await fixture.Change(first, currentPassword: OldPassword.Trim()));
            Assert.NotNull(await fixture.Profile(fixture.User, first));
            Assert.Equal(0, fixture.Mail.NotificationAttempts);
            Assert.Equal(PasswordChangeResult.Unauthorized, await fixture.Change(first, sidOverride: Guid.NewGuid()));

            fixture.Mail.FailNotification = true;
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal(PasswordChangeResult.Changed, await fixture.Change(first));
            Assert.Equal(1, fixture.Mail.NotificationAttempts);
            Assert.Equal(PasswordChangeResult.Unauthorized, await fixture.Change(first));
            Assert.Null(await fixture.Profile(fixture.User, first));
            Assert.Null(await fixture.Profile(fixture.User, second));
            Assert.Null(await fixture.Refresh(first));
            Assert.Null(await fixture.Refresh(second));
            Assert.NotNull(await fixture.Profile(fixture.Other, unrelated));
            Assert.NotNull(await fixture.Refresh(unrelated));
            Assert.Null(await fixture.Verify(code));
            Assert.False(await fixture.Reset(grant.ResetToken));
            var stored = await fixture.Database.PasswordResetChallenges.AsNoTracking()
                .SingleAsync(item => item.UserId == fixture.User.Id);
            Assert.NotNull(stored.InvalidatedAt);

            var saved = await fixture.Database.Users.AsNoTracking().SingleAsync(user => user.Id == fixture.User.Id);
            Assert.Equal(fixture.Clock.GetUtcNow().UtcDateTime, saved.UpdatedAt);
            Assert.Equal(fixture.User.FirstName, saved.FirstName);
            Assert.Equal(fixture.User.LastName, saved.LastName);
            Assert.Equal(fixture.User.Nickname, saved.Nickname);
            Assert.Equal(fixture.User.Email, saved.Email);
            Assert.Equal(fixture.User.NormalizedEmail, saved.NormalizedEmail);
            Assert.True(saved.IsActive && saved.IsEmailVerified);
            Assert.Null(await fixture.Login(fixture.User, OldPassword));
            Assert.Null(await fixture.Login(fixture.User, ChangedPassword.Trim()));
            Assert.NotNull(await fixture.Login(fixture.User, ChangedPassword));
        });

    [RegistrationMySqlFact]
    public Task Change_and_reset_racing_login_and_refresh_leave_no_old_session_valid() =>
        RunAsync(async fixture =>
        {
            var initial = await fixture.Login(fixture.User, OldPassword);
            Assert.NotNull(initial);
            await fixture.Issue(fixture.User.Email);
            var grant = await fixture.Verify(Assert.Single(fixture.Mail.Codes));
            Assert.NotNull(grant);

            var change = fixture.Change(initial);
            var reset = fixture.Reset(grant.ResetToken);
            var login = fixture.Login(fixture.User, OldPassword);
            var refresh = fixture.Refresh(initial);
            await Task.WhenAll(change, reset, login, refresh);
            var changed = await change == PasswordChangeResult.Changed;
            Assert.NotEqual(changed, await reset);
            foreach (var oldSession in new[] { initial, await login, await refresh }.OfType<TokenResponse>())
            {
                Assert.Null(await fixture.Profile(fixture.User, oldSession));
                Assert.Null(await fixture.Refresh(oldSession));
            }
            Assert.Null(await fixture.Login(fixture.User, OldPassword));
            Assert.NotNull(await fixture.Login(fixture.User, changed ? ChangedPassword : NewPassword));
            Assert.Equal(1, fixture.Mail.NotificationAttempts);
        });

    [Theory]
    [InlineData("", "eight123", "eight123")]
    [InlineData("original", "", "")]
    [InlineData("original", "short", "short")]
    [InlineData("original", " eight123 ", "eight123")]
    [InlineData("eight123", "eight123", "eight123")]
    public void Invalid_change_requests_fail_validation(string current, string replacement, string confirmation)
    {
        var request = new ChangePasswordRequest
        {
            CurrentPassword = current, NewPassword = replacement, ConfirmPassword = confirmation
        };
        Assert.False(Validator.TryValidateObject(request, new ValidationContext(request), [], validateAllProperties: true));
        var oversized = new string('p', 129);
        var tooLong = new ChangePasswordRequest { CurrentPassword = "original", NewPassword = oversized, ConfirmPassword = oversized };
        Assert.False(Validator.TryValidateObject(tooLong, new ValidationContext(tooLong), [], validateAllProperties: true));
    }

    [RegistrationMySqlFact]
    public Task Profile_update_racing_password_reset_preserves_the_new_password_and_session_revocation() =>
        RunAsync(async fixture =>
        {
            var session = await fixture.Login(fixture.User, OldPassword);
            Assert.NotNull(session);
            var profile = await fixture.Profile(fixture.User, session);
            Assert.NotNull(profile);
            var sid = Guid.Parse(new JsonWebToken(session.AccessToken).GetClaim("sid").Value);
            await fixture.Issue(fixture.User.Email);
            var grant = await fixture.Verify(Assert.Single(fixture.Mail.Codes));
            Assert.NotNull(grant);

            await using var scope = fixture.Provider.CreateAsyncScope();
            var profiles = new UserProfileService(new ProfilePrincipal(profile, sid),
                scope.ServiceProvider.GetRequiredService<ISessionStore>(), fixture.Clock);
            var update = profiles.UpdateAsync(new UpdateProfileRequest
            {
                FirstName = "Updated", LastName = "Profile", Nickname = "Concurrent"
            }, default);
            var reset = fixture.Reset(grant.ResetToken);
            await Task.WhenAll(update, reset);
            Assert.True(await reset);
            var saved = await fixture.Database.Users.AsNoTracking().SingleAsync(item => item.Id == fixture.User.Id);
            Assert.Equal(await update is null ? fixture.User.FirstName : "Updated", saved.FirstName);
            Assert.Equal(fixture.User.Email, saved.Email);
            Assert.True(saved.IsActive && saved.IsEmailVerified);
            Assert.Null(await fixture.Login(fixture.User, OldPassword));
            Assert.NotNull(await fixture.Login(fixture.User, NewPassword));
            Assert.Null(await fixture.Profile(fixture.User, session));
            Assert.Null(await fixture.Refresh(session));
            Assert.Null(await profiles.UpdateAsync(new UpdateProfileRequest
            {
                FirstName = "Rejected", LastName = "Profile"
            }, default));
        });

    private sealed class ProfilePrincipal(AccountProfile profile, Guid sid) : ICurrentUser
    {
        public Guid? UserId => profile.Id;
        public Guid? SessionId => sid;
        public AccountProfile? Profile => profile;
    }

    [RegistrationMySqlFact]
    public Task Concurrent_reset_consumes_once_and_revokes_only_the_owners_sessions() =>
        RunAsync(async fixture =>
        {
            var first = await fixture.Login(fixture.User, OldPassword);
            var second = await fixture.Login(fixture.User, OldPassword);
            var unrelated = await fixture.Login(fixture.Other, OldPassword);
            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.NotNull(unrelated);
            await fixture.Issue("unknown@example.invalid");
            Assert.Empty(fixture.Mail.Codes);
            await fixture.Issue(fixture.User.Email.ToUpperInvariant());
            var code = Assert.Single(fixture.Mail.Codes);
            var verifications = await Task.WhenAll(fixture.Verify(code), fixture.Verify(code));
            var grant = Assert.Single(verifications.OfType<ResetGrantResponse>());
            Assert.Equal(600, grant.ExpiresIn);
            Assert.Null(await fixture.Verify(code));
            Assert.False(await fixture.Reset(new string('A', 64)));
            fixture.Mail.FailNotification = true;
            var results = await Task.WhenAll(fixture.Reset(grant.ResetToken), fixture.Reset(grant.ResetToken));
            Assert.Single(results, result => result);
            Assert.False(await fixture.Reset(grant.ResetToken));
            Assert.Equal(1, fixture.Mail.NotificationAttempts);
            Assert.Null(await fixture.Login(fixture.User, OldPassword));
            Assert.Null(await fixture.Login(fixture.User, NewPassword.Trim()));
            Assert.NotNull(await fixture.Login(fixture.User, NewPassword));
            Assert.Null(await fixture.Profile(fixture.User, first));
            Assert.Null(await fixture.Profile(fixture.User, second));
            Assert.Null(await fixture.Refresh(first));
            Assert.Null(await fixture.Refresh(second));
            Assert.NotNull(await fixture.Profile(fixture.Other, unrelated));
            Assert.NotNull(await fixture.Refresh(unrelated));
        });

    [RegistrationMySqlFact]
    public Task Cooldown_hourly_limits_expiration_and_replacement_are_enforced() =>
        RunAsync(async fixture =>
        {
            await fixture.Issue(fixture.User.Email);
            await fixture.Issue(fixture.User.Email);
            var initial = Assert.Single(fixture.Mail.Codes);
            var initialGrant = (await fixture.Verify(initial))!;
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
            await fixture.Issue(fixture.User.Email);
            Assert.False(await fixture.Reset(initialGrant.ResetToken));
            Assert.Null(await fixture.Verify(initial));
            for (var challenge = 0; challenge < 3; challenge++)
            {
                var code = fixture.Mail.Codes.Last();
                for (var attempt = 0; attempt < 5; attempt++)
                {
                    Assert.Null(await fixture.Verify(code == "000000" ? "000001" : "000000"));
                }
                Assert.Null(await fixture.Verify(code));
                fixture.Clock.Advance(TimeSpan.FromMinutes(1));
                await fixture.Issue(fixture.User.Email);
            }

            var last = fixture.Mail.Codes.Last();
            // One success and three exhausted challenges have used sixteen slots.
            for (var attempt = 0; attempt < 4; attempt++)
            {
                Assert.Null(await fixture.Verify(last == "000000" ? "000001" : "000000"));
            }
            Assert.Null(await fixture.Verify(last));
            Assert.Equal(20, await fixture.Database.PasswordResetAttempts.CountAsync(item => item.UserId == fixture.User.Id));
            fixture.Clock.Advance(TimeSpan.FromMinutes(1));
            await fixture.Issue(fixture.User.Email);
            Assert.Equal(5, fixture.Mail.Codes.Count);
            Assert.NotNull(await fixture.Login(fixture.User, OldPassword));

            fixture.Clock.Advance(TimeSpan.FromHours(1));
            await fixture.Issue(fixture.User.Email);
            fixture.Clock.Advance(TimeSpan.FromMinutes(10));
            Assert.Null(await fixture.Verify(fixture.Mail.Codes.Last()));
            await fixture.Issue(fixture.User.Email);
            var expiring = (await fixture.Verify(fixture.Mail.Codes.Last()))!;
            fixture.Clock.Advance(TimeSpan.FromMinutes(10));
            Assert.False(await fixture.Reset(expiring.ResetToken));
        });

    [RegistrationMySqlFact]
    public Task Old_password_verified_before_reset_cannot_create_a_session_after_reset() =>
        RunAsync(async fixture =>
        {
            await fixture.Issue(fixture.User.Email);
            var grant = (await fixture.Verify(Assert.Single(fixture.Mail.Codes)))!;
            var checkedPassword = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var login = Task.Run(async () =>
            {
                await using var scope = fixture.Provider.CreateAsyncScope();
                var services = scope.ServiceProvider;
                var verifier = new PausedVerifier(services.GetRequiredService<ILoginPasswordVerifier>(), checkedPassword, resume);
                return await new LoginService(services.GetRequiredService<ILoginStore>(), verifier,
                    services.GetRequiredService<SessionService>()).LoginAsync(fixture.User.NormalizedEmail, OldPassword, default);
            });

            try
            {
                await checkedPassword.Task.WaitAsync(TimeSpan.FromSeconds(15));
                Assert.True(await fixture.Reset(grant.ResetToken));
            }
            finally
            {
                resume.TrySetResult();
            }

            Assert.Null(await login);
            Assert.False(await fixture.Database.UserSessions.AnyAsync(session => session.UserId == fixture.User.Id));
            Assert.NotNull(await fixture.Login(fixture.User, NewPassword));
        });

    [Theory]
    [InlineData("short", "short")]
    [InlineData(" replacement test password ", "replacement test password")]
    public void Invalid_password_pairs_fail_request_validation(string password, string confirmation)
    {
        var request = new ResetPasswordRequest
        {
            ResetToken = "fixture-only", NewPassword = password, ConfirmPassword = confirmation
        };
        Assert.False(Validator.TryValidateObject(request, new ValidationContext(request), [], validateAllProperties: true));
    }

    private static async Task RunAsync(Func<Fixture, Task> test)
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["Jwt:Issuer"] = "recovery-tests",
            ["Jwt:Audience"] = "recovery-api",
            ["EmailVerification:HmacKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        }).Build();
        var services = new ServiceCollection();
        var clock = new VerificationTestClock();
        var mail = new FakeMail();
        services.AddLogging();
        services.AddInfrastructure(connection.ConnectionString);
        services.AddEmailVerification(config, development: true);
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IPasswordRecoveryEmailSender>(mail);
        services.AddSingleton<IAccessTokenService>(new JwtAccessTokenService(config, clock));
        services.AddScoped<LoginService>();
        services.AddScoped<SessionService>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IRegistrationPasswordHasher>();
        var user = NewUser();
        var other = NewUser();
        try
        {
            db.Users.AddRange(user, other);
            await db.SaveChangesAsync();
            await test(new Fixture(provider, db, clock, mail, user, other));
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM Users WHERE Id IN ({user.Id}, {other.Id})");
        }

        User NewUser()
        {
            var email = $"recovery-{Guid.NewGuid():N}@example.invalid";
            var account = new User("Recovery", "Test", null, email, hasher.Hash(email, OldPassword));
            account.VerifyEmail(clock.GetUtcNow().UtcDateTime);
            return account;
        }
    }

    private sealed class Fixture(IServiceProvider provider, PaceDbContext database, VerificationTestClock clock,
        FakeMail mail, User user, User other)
    {
        public IServiceProvider Provider => provider;
        public PaceDbContext Database => database;
        public VerificationTestClock Clock => clock;
        public FakeMail Mail => mail;
        public User User => user;
        public User Other => other;

        public Task Issue(string email) => Use<PasswordResetService, bool>(async service =>
        {
            await service.IssueAsync(email, default);
            return true;
        });
        public Task<ResetGrantResponse?> Verify(string code) =>
            Use<PasswordResetService, ResetGrantResponse?>(service => service.VerifyAsync(user.Email, code, default));
        public Task<bool> Reset(string token) =>
            Use<PasswordResetService, bool>(service => service.ResetAsync(token, NewPassword, default));
        public Task<TokenResponse?> Login(User account, string password) =>
            Use<LoginService, TokenResponse?>(service => service.LoginAsync(account.NormalizedEmail, password, default));
        public Task<TokenResponse?> Refresh(TokenResponse tokens) =>
            Use<SessionService, TokenResponse?>(service => service.RefreshAsync(tokens.RefreshToken, default));
        public Task<AccountProfile?> Profile(User account, TokenResponse tokens) =>
            Use<ISessionStore, AccountProfile?>(store => store.FindEligibleProfileAsync(account.Id,
                Guid.Parse(new JsonWebToken(tokens.AccessToken).GetClaim("sid").Value),
                clock.GetUtcNow().UtcDateTime, default));

        public async Task<PasswordChangeResult> Change(TokenResponse token, string currentPassword = OldPassword,
            Guid? sidOverride = null)
        {
            await using var scope = provider.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var profile = new AccountProfile(user.Id, user.FirstName, user.LastName, user.Nickname,
                user.DisplayName, user.Email, user.IsEmailVerified);
            var sid = sidOverride ?? Guid.Parse(new JsonWebToken(token.AccessToken).GetClaim("sid").Value);
            var change = new PasswordChangeService(new ProfilePrincipal(profile, sid),
                services.GetRequiredService<ISessionStore>(), services.GetRequiredService<ILoginPasswordVerifier>(),
                services.GetRequiredService<PasswordCredentialUpdater>(), mail, clock);
            return await change.ChangeAsync(new ChangePasswordRequest
            {
                CurrentPassword = currentPassword, NewPassword = ChangedPassword, ConfirmPassword = ChangedPassword
            }, default);
        }

        private async Task<TResult> Use<TService, TResult>(Func<TService, Task<TResult>> operation) where TService : notnull
        {
            await using var scope = provider.CreateAsyncScope();
            return await operation(scope.ServiceProvider.GetRequiredService<TService>());
        }
    }

    private sealed class FakeMail : IPasswordRecoveryEmailSender
    {
        public List<string> Codes { get; } = [];
        public bool FailNotification { get; set; }
        public int NotificationAttempts { get; private set; }

        public Task<bool> SendResetCodeAsync(string email, string name, string code, CancellationToken cancellationToken)
        {
            Codes.Add(code);
            return Task.FromResult(true);
        }

        public Task<bool> SendPasswordChangedAsync(string email, string name, CancellationToken cancellationToken)
        {
            NotificationAttempts++;
            return Task.FromResult(!FailNotification);
        }
    }

    private sealed class PausedVerifier(ILoginPasswordVerifier verifier, TaskCompletionSource verified,
        TaskCompletionSource resume) : ILoginPasswordVerifier
    {
        public bool Verify(User? user, string password, out string? upgradedHash)
        {
            var result = verifier.Verify(user, password, out upgradedHash);
            if (result)
            {
                verified.TrySetResult();
                resume.Task.WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
            }
            return result;
        }
    }
}
