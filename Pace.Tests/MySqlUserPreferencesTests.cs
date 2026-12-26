using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using MySql.Data.MySqlClient;
using Pace.Api.Authentication;
using Pace.Api.Controllers;
using Pace.Application.Accounts;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;

namespace Pace.Tests;

public sealed class MySqlUserPreferencesTests
{
    private const string Route = "/api/users/me/preferences";
    private const string Password = " fictional preferences password ";

    [Fact]
    public void Master_switches_suppress_only_their_group_and_preserve_choices()
    {
        var settings = new UserPreferences(Guid.NewGuid(), DateTime.UtcNow);
        var selected = settings.GetNotifications() with { OverdueReminderAlerts = false, RemainingBalanceReminder = true };
        settings.SetNotifications(selected with { NotificationsEnabled = false }, DateTime.UtcNow);
        var spendingOff = settings.GetNotifications();
        Assert.All(Enum.GetValues<SpendingNotification>(), alert => Assert.False(spendingOff.Allows(alert)));
        Assert.True(spendingOff.RemainingBalanceReminder);
        Assert.True(spendingOff.Allows(PersonalReminderAlert.Upcoming));
        Assert.False(spendingOff.Allows(PersonalReminderAlert.Overdue));

        settings.SetNotifications(selected with { PersonalRemindersEnabled = false }, DateTime.UtcNow);
        var personalOff = settings.GetNotifications();
        Assert.All(Enum.GetValues<PersonalReminderAlert>(), alert => Assert.False(personalOff.Allows(alert)));
        Assert.True(personalOff.UpcomingReminderAlerts);
        Assert.True(personalOff.Allows(SpendingNotification.RemainingBalanceReminder));

        settings.SetNotifications(selected, DateTime.UtcNow);
        var restored = settings.GetNotifications();
        Assert.True(restored.Allows(PersonalReminderAlert.Upcoming));
        Assert.False(restored.Allows(PersonalReminderAlert.Overdue));
        Assert.True(restored.Allows(SpendingNotification.RemainingBalanceReminder));
    }

    [RegistrationMySqlFact]
    public async Task Preferences_are_private_persistent_and_update_only_on_changes()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");
        var clock = new VerificationTestClock();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(UserPreferencesController).Assembly.GetName().Name
        });
        builder.WebHost.UseTestServer();
        builder.Configuration["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration["Jwt:Issuer"] = "preferences-tests";
        builder.Configuration["Jwt:Audience"] = "preferences-test-api";
        builder.Services.AddControllers().AddJsonOptions(options => options.AllowInputFormatterExceptionMessages = false);
        builder.Services.AddInfrastructure(connection.ConnectionString);
        builder.Services.AddScoped<RegistrationService>();
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddPaceAuthentication(builder.Configuration);
        await using var api = builder.Build();
        api.UseAuthentication();
        api.UseAuthorization();
        api.MapControllers();
        await api.StartAsync();
        using var client = api.GetTestClient();
        await using var scope = api.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var sessions = scope.ServiceProvider.GetRequiredService<SessionService>();
        var email = $"preferences-{Guid.NewGuid():N}@example.invalid";
        var otherEmail = $"preferences-{Guid.NewGuid():N}@example.invalid";
        var picture = Guid.NewGuid();
        try
        {
            var owner = await Register(email);
            var other = await Register(otherEmail);
            var initial = await ReadSettings(owner.Id);
            Assert.Equal("system", initial.Theme);
            Assert.Equal("NGN", initial.Currency);
            Assert.Equal("Africa/Lagos", initial.Timezone);
            var defaults = new NotificationSettings(true, true, true, true, false, true, true, true, true, true, true, true);
            Assert.Equal(defaults, initial.GetNotifications());
            Assert.Equal(initial.CreatedAt, initial.UpdatedAt);
            Assert.Equal("system", (await ReadSettings(other.Id)).Theme);
            owner.VerifyEmail(clock.GetUtcNow().UtcDateTime);
            owner.SetProfilePicture(picture, clock.GetUtcNow().UtcDateTime);
            other.VerifyEmail(clock.GetUtcNow().UtcDateTime);
            await database.SaveChangesAsync();
            var original = await ReadUser(owner.Id);

            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Route)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Put(new { theme = "light" })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await PutNotifications(defaults)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await PutRegional("currency", new { currency = "USD" })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await PutRegional("timezone", new { timezone = "Europe/London" })).StatusCode);
            var ownerTokens = await Login(email);
            Authorize(ownerTokens);
            Assert.Equal("system", (await Get()).Theme);
            Assert.Equal(defaults, (await Get()).Notifications);

            foreach (var invalid in new object[]
            {
                new { }, new { theme = (string?)null }, new { theme = "" }, new { theme = " " },
                new { theme = "Dark" }, new { theme = " dark " }, new { theme = "blue" },
                new { theme = 1 }, new { theme = "dark", userId = other.Id },
                new { theme = "dark", notifications = true }
            })
            {
                Assert.Equal(HttpStatusCode.BadRequest, (await Put(invalid)).StatusCode);
            }
            Assert.Equal(initial.UpdatedAt, (await ReadSettings(owner.Id)).UpdatedAt);
            var notificationJson = JsonSerializer.SerializeToElement(defaults, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var fields = notificationJson.EnumerateObject().ToDictionary(
                property => property.Name, property => (object?)property.Value);
            foreach (var field in fields.Keys)
            {
                var omitted = new Dictionary<string, object?>(fields);
                omitted.Remove(field);
                Assert.Equal(HttpStatusCode.BadRequest, (await PutNotifications(omitted)).StatusCode);
            }
            foreach (var value in new object?[] { null, "false", 1 })
            {
                var invalid = new Dictionary<string, object?>(fields) { ["personalRemindersEnabled"] = value };
                Assert.Equal(HttpStatusCode.BadRequest, (await PutNotifications(invalid)).StatusCode);
            }
            foreach (var field in new[] { "userId", "theme", "timezone" })
            {
                var unexpected = new Dictionary<string, object?>(fields) { [field] = other.Id };
                Assert.Equal(HttpStatusCode.BadRequest, (await PutNotifications(unexpected)).StatusCode);
            }
            Assert.Equal(initial.UpdatedAt, (await ReadSettings(owner.Id)).UpdatedAt);

            foreach (var theme in new[] { "light", "dark", "system" })
            {
                clock.Advance(TimeSpan.FromMinutes(1));
                var response = await Put(new { theme }, $"?userId={other.Id}");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(theme, (await response.Content.ReadFromJsonAsync<PreferencesResponse>())?.Theme);
                Assert.Equal(theme, (await Get()).Theme);
                var changed = await ReadSettings(owner.Id);
                Assert.Equal(clock.GetUtcNow().UtcDateTime, changed.UpdatedAt);
                Assert.Equal(initial.CreatedAt, changed.CreatedAt);
            }
            var unchanged = await ReadSettings(owner.Id);
            clock.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal(HttpStatusCode.OK, (await Put(new { theme = "system" })).StatusCode);
            Assert.Equal(unchanged.UpdatedAt, (await ReadSettings(owner.Id)).UpdatedAt);
            Assert.Equal("system", (await ReadSettings(other.Id)).Theme);

            var selected = new NotificationSettings(false, false, true, false, true, false, false, true,
                false, true, true, false);
            var updates = await Task.WhenAll(Put(new { theme = "light" }), PutNotifications(selected, $"?userId={other.Id}"));
            Assert.All(updates, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            using var themeBody = JsonDocument.Parse(await updates[0].Content.ReadAsStringAsync());
            Assert.Single(themeBody.RootElement.EnumerateObject());
            var updated = await updates[1].Content.ReadFromJsonAsync<FullPreferencesResponse>();
            Assert.Equal(selected, updated?.Notifications);
            var last = (await Get()).Theme;
            Assert.Equal("light", last);
            Assert.Equal(last, (await ReadSettings(owner.Id)).Theme);
            Assert.Equal(clock.GetUtcNow().UtcDateTime, (await ReadSettings(owner.Id)).UpdatedAt);
            Assert.Equal(selected, (await Get()).Notifications);
            Assert.Equal(defaults, (await ReadSettings(other.Id)).GetNotifications());
            var changedAt = (await ReadSettings(owner.Id)).UpdatedAt;
            clock.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal(HttpStatusCode.OK, (await PutNotifications(selected)).StatusCode);
            Assert.Equal(changedAt, (await ReadSettings(owner.Id)).UpdatedAt);

            var masterSwap = selected with { NotificationsEnabled = true, PersonalRemindersEnabled = false };
            Assert.Equal(HttpStatusCode.OK, (await PutNotifications(masterSwap)).StatusCode);
            var suppressed = (await Get()).Notifications;
            Assert.Equal(masterSwap, suppressed);
            Assert.True(suppressed.Allows(SpendingNotification.RemainingBalanceReminder));
            Assert.False(suppressed.Allows(PersonalReminderAlert.Upcoming));
            var restored = masterSwap with { PersonalRemindersEnabled = true };
            Assert.Equal(HttpStatusCode.OK, (await PutNotifications(restored)).StatusCode);
            Assert.True((await Get()).Notifications.Allows(PersonalReminderAlert.Upcoming));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);

            var beforeRegional = (await ReadSettings(owner.Id)).UpdatedAt;
            foreach (var invalid in new object[] { new { }, new { currency = (string?)null }, new { currency = "" },
                new { currency = "usd" }, new { currency = "JPY" }, new { currency = " USD" },
                new { currency = "USD", userId = other.Id } })
            {
                Assert.Equal(HttpStatusCode.BadRequest, (await PutRegional("currency", invalid)).StatusCode);
            }
            foreach (var invalid in new object[] { new { }, new { timezone = (string?)null }, new { timezone = "" },
                new { timezone = "+01:00" }, new { timezone = "UTC+01:00" }, new { timezone = "Eastern Standard Time" }, new { timezone = "bad/zone" },
                new { timezone = "America/New_York", currency = "USD" } })
            {
                Assert.Equal(HttpStatusCode.BadRequest, (await PutRegional("timezone", invalid)).StatusCode);
            }
            Assert.Equal(beforeRegional, (await ReadSettings(owner.Id)).UpdatedAt);
            clock.Advance(TimeSpan.FromMinutes(1));
            var regional = await Task.WhenAll(PutRegional("currency", new { currency = "USD" }),
                PutRegional("timezone", new { timezone = "America/New_York" }));
            Assert.All(regional, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            var savedRegion = await Get();
            Assert.Equal("USD", savedRegion.Currency);
            Assert.Equal("America/New_York", savedRegion.Timezone);
            Assert.Equal(last, savedRegion.Theme);
            Assert.Equal(restored, savedRegion.Notifications);
            Assert.Equal(clock.GetUtcNow().UtcDateTime, (await ReadSettings(owner.Id)).UpdatedAt);
            clock.Advance(TimeSpan.FromMinutes(1));
            using var currencyNoOp = await PutRegional("currency", new { currency = "USD" });
            using var timezoneNoOp = await PutRegional("timezone", new { timezone = "America/New_York" });
            Assert.Equal(HttpStatusCode.OK, currencyNoOp.StatusCode);
            Assert.Equal(HttpStatusCode.OK, timezoneNoOp.StatusCode);
            Assert.Equal(clock.GetUtcNow().UtcDateTime.AddMinutes(-1), (await ReadSettings(owner.Id)).UpdatedAt);
            using var notificationsAgain = await PutNotifications(restored);
            Assert.Equal(savedRegion, await notificationsAgain.Content.ReadFromJsonAsync<FullPreferencesResponse>());
            Assert.Equal("NGN", (await ReadSettings(other.Id)).Currency);
            Assert.Equal("Africa/Lagos", (await ReadSettings(other.Id)).Timezone);

            var scheduleUrl = $"{Route}/notifications/schedule";
            var custom = new NotificationSchedule { IncomeTime = "11:15", ExpenseReminder = false, WeeklyTime = "18:30" };
            Assert.Equal(HttpStatusCode.BadRequest,
                (await client.PutAsJsonAsync(scheduleUrl, custom with { IncomeTime = "24:30" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(scheduleUrl, custom)).StatusCode);
            Assert.Equal(custom, (await Get()).Schedule);
            Assert.Null((await ReadSettings(other.Id)).Schedule);

            var saved = await ReadUser(owner.Id);
            Assert.Equal(original.FirstName, saved.FirstName);
            Assert.Equal(original.LastName, saved.LastName);
            Assert.Equal(original.Nickname, saved.Nickname);
            Assert.Equal(original.Email, saved.Email);
            Assert.Equal(original.NormalizedEmail, saved.NormalizedEmail);
            Assert.Equal(original.PasswordHash, saved.PasswordHash);
            Assert.Equal(original.CreatedAt, saved.CreatedAt);
            Assert.Equal(original.UpdatedAt, saved.UpdatedAt);
            Assert.Equal(picture, saved.ProfilePictureId);
            Assert.True(saved.IsActive && saved.IsEmailVerified);

            await sessions.LogoutAsync(ownerTokens.RefreshToken, default);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Route)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Put(new { theme = "dark" })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await PutNotifications(defaults)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await PutRegional("currency", new { currency = "GBP" })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await PutRegional("timezone", new { timezone = "Europe/London" })).StatusCode);
            Authorize(await Login(email));
            Assert.Equal(last, (await Get()).Theme);
            Assert.Equal(restored, (await Get()).Notifications);
            Assert.Equal("USD", (await Get()).Currency);
            Assert.Equal("America/New_York", (await Get()).Timezone);

            var otherTokens = await Login(otherEmail);
            Authorize(otherTokens);
            Assert.Equal("system", (await client.GetFromJsonAsync<PreferencesResponse>($"{Route}?userId={owner.Id}"))?.Theme);
            var sid = Guid.Parse(new JsonWebToken(otherTokens.AccessToken).GetClaim("sid").Value);
            clock.Advance(TimeSpan.FromMinutes(2));
            var expires = clock.GetUtcNow().UtcDateTime.AddSeconds(-1);
            await database.Database.ExecuteSqlInterpolatedAsync($"UPDATE UserSessions SET ExpiresAt = {expires} WHERE Id = {sid}");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Route)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Put(new { theme = "dark" })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await PutNotifications(defaults)).StatusCode);
        }
        finally
        {
            await database.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM Users WHERE NormalizedEmail IN ({User.NormalizeEmail(email)}, {User.NormalizeEmail(otherEmail)})");
        }

        async Task<User> Register(string address)
        {
            var registration = scope.ServiceProvider.GetRequiredService<RegistrationService>();
            var result = await registration.RegisterAsync(new RegistrationRequest
            {
                Email = address, FirstName = "Theme", LastName = "Test", Nickname = "Fixture",
                Password = Password, ConfirmPassword = Password
            });
            Assert.NotNull(result.Account);
            return await database.Users.SingleAsync(user => user.Id == result.Account.Id);
        }

        async Task<TokenResponse> Login(string address)
        {
            client.DefaultRequestHeaders.Authorization = null;
            var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = address, Password = Password });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
        }

        void Authorize(TokenResponse response) =>
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", response.AccessToken);
        async Task<FullPreferencesResponse> Get() => (await client.GetFromJsonAsync<FullPreferencesResponse>(Route))!;
        Task<HttpResponseMessage> PutNotifications(object payload, string query = "") =>
            client.PutAsJsonAsync($"{Route}/notifications{query}", payload);
        Task<HttpResponseMessage> Put(object payload, string query = "") =>
            client.PutAsJsonAsync($"{Route}/theme{query}", payload);
        Task<HttpResponseMessage> PutRegional(string preference, object payload) =>
            client.PutAsJsonAsync($"{Route}/{preference}", payload);
        Task<User> ReadUser(Guid id) => database.Users.AsNoTracking().SingleAsync(user => user.Id == id);
        Task<UserPreferences> ReadSettings(Guid id) =>
            database.UserPreferences.AsNoTracking().SingleAsync(settings => settings.UserId == id);
    }
}
