using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using MySql.Data.MySqlClient;
using Pace.Api.Authentication;
using Pace.Api.Controllers;
using Pace.Application.Dashboard;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;
using Pace.Infrastructure.Push;
using Pace.Infrastructure.Security;

namespace Pace.Tests;

public sealed class PersonalReminderPushTests
{
    [Theory]
    [InlineData("http://fcm.googleapis.com/fcm/send/token")]
    [InlineData("https://127.0.0.1/fcm/send/token")]
    [InlineData("https://fcm.googleapis.com.evil.invalid/fcm/send/token")]
    [InlineData("https://fcm.googleapis.com@localhost/fcm/send/token")]
    [InlineData("https://web.push.apple.com:444/token")]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/../secret")]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc?url=http://localhost")]
    public void Rejects_untrusted_destinations(string endpoint)
    {
        Assert.False(PushEndpoint.Valid(endpoint));
        foreach (var ip in new[] { "127.0.0.1", "10.0.0.1", "169.254.169.254", "172.16.1.1", "192.168.1.1", "::1" })
            Assert.False(PushEndpoint.PublicAddress(IPAddress.Parse(ip)));
    }

    [Fact]
    public void Monthly_completion_preserves_original_day_and_skips_stale_periods()
    {
        var row = new PersonalReminder(Guid.NewGuid());
        row.Configure("test", new(2026, 1, 31), new(9, 0), "Africa/Lagos", "monthly", 30);
        row.Complete(DateTime.UtcNow, row.Occurrence);
        Assert.Equal(new DateOnly(2026, 2, 28), row.Occurrence);
        row.Complete(DateTime.UtcNow, row.Occurrence);
        Assert.Equal(new DateOnly(2026, 3, 31), row.Occurrence);
        Assert.Equal(new DateOnly(2028, 2, 29), row.LatestOnOrBefore(new(2028, 3, 1)));
    }

    [Fact]
    public void Changing_time_or_zone_does_not_reopen_a_completed_recurring_period()
    {
        var row = new PersonalReminder(Guid.NewGuid());
        var start = new DateOnly(2026, 1, 31);
        row.Configure("test", start, new(9, 0), "Africa/Lagos", "monthly", 30);
        row.Complete(DateTime.UtcNow, start);
        row.Configure("test", start, new(11, 0), "America/New_York", "monthly", 30);
        Assert.Equal(new DateOnly(2026, 2, 28), row.Occurrence);
    }

    [Fact]
    public void Malformed_or_mismatched_vapid_keys_do_not_enable_push()
    {
        var config = new ConfigurationManager();
        var keys = Keys();
        config["WebPush:PublicKey"] = keys.Public;
        config["WebPush:PrivateKey"] = Keys().Private;
        config["WebPush:Subject"] = "mailto:test@example.invalid";
        Assert.False(new PushSettings(config).Enabled);
        config["WebPush:PrivateKey"] = new string('!', 43);
        Assert.False(new PushSettings(config).Enabled);
    }

    private static (string Public, string Private) Keys()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = ec.ExportParameters(true);
        return (WebEncoders.Base64UrlEncode(new byte[] { 4 }.Concat(p.Q.X!).Concat(p.Q.Y!).ToArray()),
            WebEncoders.Base64UrlEncode(p.D!));
    }

    private sealed class MockProvider : HttpMessageHandler
    {
        public ConcurrentBag<string> Requests { get; } = [];
        public bool SignedAndEncrypted { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = await request.Content!.ReadAsByteArrayAsync(token);
            SignedAndEncrypted = request.Headers.Authorization?.Scheme.Equals("vapid", StringComparison.OrdinalIgnoreCase) == true
                && request.Content.Headers.ContentEncoding.Contains("aes128gcm") && body.Length > 100;
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(path);
            var status = path.EndsWith("expired") ? HttpStatusCode.Gone :
                Requests.Count(p => p == path) == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Created;
            var response = new HttpResponseMessage(status) { Content = new StringContent("") };
            if (status == HttpStatusCode.ServiceUnavailable)
                response.Headers.RetryAfter = new(TimeSpan.FromMinutes(3));
            return response;
        }
    }

    [RegistrationMySqlFact]
    public async Task Owned_reminders_queue_each_device_once_retry_and_keep_inbox_on_push_failure()
    {
        var database = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(database.Server is "127.0.0.1" or "::1" &&
            database.ConnectionProtocol == MySqlConnectionProtocol.Tcp && database.Database == "pace_registration_test");
        var clock = new VerificationTestClock();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            { ApplicationName = typeof(RemindersController).Assembly.GetName().Name });
        builder.WebHost.UseTestServer();
        var config = builder.Configuration;
        config["Jwt:Issuer"] = "local";
        config["Jwt:Audience"] = "tests";
        config["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var keys = Keys();
        config["WebPush:PublicKey"] = keys.Public;
        config["WebPush:PrivateKey"] = keys.Private;
        config["WebPush:Subject"] = "mailto:test@example.invalid";
        builder.Services.AddControllers();
        builder.Services.AddInfrastructure(database.ConnectionString);
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddPaceAuthentication(config);
        var provider = new MockProvider();
        using var transport = new HttpClient(provider);
        builder.Services.AddSingleton<IPushSender>(new WebPushSender(transport, new PushSettings(config)));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;
        var ids = new List<Guid>();
        HttpClient Account()
        {
            var user = new User("Local", "Test", null, $"{Guid.NewGuid():N}@example.invalid", "unused");
            user.VerifyEmail(now);
            var session = new UserSession(user.Id, now);
            var prefs = new UserPreferences(user.Id, now);
            prefs.SetNotifications(prefs.GetNotifications() with { NotificationsEnabled = false }, now);
            ids.Add(user.Id);
            db.AddRange(user, session, prefs);
            var client = app.GetTestClient();
            var jwt = new JwtAccessTokenService(config, TimeProvider.System).Create(user.Id, session.Id);
            client.DefaultRequestHeaders.Authorization = new("Bearer", jwt.AccessToken);
            return client;
        }
        async Task Drain()
        {
            await using var worker = app.Services.CreateAsyncScope();
            await worker.ServiceProvider.GetRequiredService<PushDispatcher>().DrainAsync(default);
        }
        const string reminders = "/api/reminders";
        const string subscriptions = "/api/push/subscriptions";
        try
        {
            using var anonymous = app.GetTestClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(reminders)).StatusCode);
            using var client = Account();
            using var other = Account();
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var owner = ids[0];
            var schedule = scope.ServiceProvider.GetRequiredService<FinancialNotificationSchedule>();
            var browser = new SubscriptionKeys(Keys().Public, WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(16)));
            var url = $"https://fcm.googleapis.com/fcm/send/{owner:N}";
            var request = new SubscribeRequest(url, browser);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(subscriptions, request)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(subscriptions,
                request with { Endpoint = "https://localhost/test" })).StatusCode);
            Assert.Equal(keys.Public, (await client.GetFromJsonAsync<JsonElement>("/api/push/public-key")).GetProperty("publicKey").GetString());
            using var subscribed = await client.PostAsJsonAsync(subscriptions, request);
            Assert.Equal(HttpStatusCode.Created, subscribed.StatusCode);
            var device = (await subscribed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(subscriptions, request)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsJsonAsync(subscriptions, request)).StatusCode);
            await other.DeleteAsync($"{subscriptions}/{device}");
            (await client.PostAsJsonAsync(subscriptions, request with { Endpoint = url + "expired" })).EnsureSuccessStatusCode();

            var input = new ReminderRequest("Meeting", new(2026, 12, 10), "01:20", "Africa/Lagos");
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(reminders, input with { Timezone = "Invalid" })).StatusCode);
            using var created = await client.PostAsJsonAsync(reminders, input);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var path = created.Headers.Location!.AbsolutePath;
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync(path, input)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsync(path + "/complete", null)).StatusCode);
            (await client.PutAsJsonAsync(path, input with { Title = "Updated" })).EnsureSuccessStatusCode();
            Assert.Equal("Updated", (await client.GetFromJsonAsync<JsonElement>(path)).GetProperty("title").GetString());
            Assert.Equal(1, (await client.GetFromJsonAsync<JsonElement>(reminders)).GetProperty("items").GetArrayLength());
            Assert.Contains(owner, await schedule.DueAsync(default));
            Assert.True(await schedule.RunDueAsync(owner, default));
            Assert.False(await schedule.RunDueAsync(owner, default));
            var inbox = (await client.GetFromJsonAsync<FinancialNotificationPage>("/api/notifications"))!;
            var alert = Assert.Single(inbox.Items);
            Assert.Equal("personal_upcoming", alert.Kind);
            Assert.Equal(path[4..], alert.DeepLink);
            Assert.Empty((await other.GetFromJsonAsync<FinancialNotificationPage>("/api/notifications"))!.Items);
            var jobs = db.PushDeliveries.Where(j => j.NotificationId == alert.Id);
            Assert.Equal(2, await jobs.CountAsync());
            await Task.WhenAll(Drain(), Drain());
            Assert.Equal(2, provider.Requests.Count);
            Assert.True(provider.SignedAndEncrypted);
            Assert.Single(await db.PushDevices.Where(d => d.UserId == owner).ToListAsync());
            Assert.Equal(1, (await jobs.SingleAsync()).Attempts);
            Assert.Single((await client.GetFromJsonAsync<FinancialNotificationPage>("/api/notifications"))!.Items);
            clock.Advance(TimeSpan.FromMinutes(1));
            await Drain();
            Assert.Equal(2, provider.Requests.Count);
            clock.Advance(TimeSpan.FromMinutes(2));
            await Drain();
            Assert.Equal(3, provider.Requests.Count);
            Assert.Empty(await jobs.ToListAsync());
            clock.Advance(TimeSpan.FromMinutes(17));
            Assert.True(await schedule.RunDueAsync(owner, default));
            Assert.Contains((await client.GetFromJsonAsync<FinancialNotificationPage>("/api/notifications"))!.Items,
                n => n.Kind == "personal_overdue");
            (await client.PutAsync(path + "/complete", null)).EnsureSuccessStatusCode();
            await Drain();
            Assert.Equal(3, provider.Requests.Count);
            (await client.DeleteAsync(path)).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
            // Last week's overdue occurrence is still shown at 01:20, before today's 09:00 reminder.
            using var recurring = await client.PostAsJsonAsync(reminders, input with
            {
                Recurrence = "weekly", Date = input.Date.AddDays(-7), Time = "09:00"
            });
            var occurrence = (await recurring.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("occurrenceId").GetGuid();
            var complete = recurring.Headers.Location!.AbsolutePath + "/complete?occurrenceId=" + occurrence;
            using var advanced = await client.PutAsync(complete, null);
            advanced.EnsureSuccessStatusCode();
            Assert.Equal("2026-12-10", (await advanced.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("occurrence").GetString());
            Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsync(complete, null)).StatusCode);

            // A preference change after enqueue cancels delivery without removing the inbox item.
            var prefs = await db.UserPreferences.SingleAsync(p => p.UserId == owner);
            prefs.SetNotifications(prefs.GetNotifications() with { NotificationsEnabled = true }, clock.GetUtcNow().UtcDateTime);
            var financial = new FinancialNotification(Guid.NewGuid(), owner, "daily_approaching", "daily:test",
                DateOnly.FromDateTime(now), "NGN", null, clock.GetUtcNow().UtcDateTime);
            db.FinancialNotifications.Add(financial);
            await db.SaveChangesAsync();
            Assert.True(await db.PushDeliveries.AnyAsync(j => j.NotificationId == financial.Id));
            prefs.SetNotifications(prefs.GetNotifications() with { ApproachingLimitAlert = false }, clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync();
            await Drain();
            Assert.Equal(3, provider.Requests.Count);
            Assert.False(await db.PushDeliveries.AnyAsync(j => j.NotificationId == financial.Id));
            Assert.True(await db.FinancialNotifications.AnyAsync(n => n.Id == financial.Id));

            (await client.DeleteAsync($"{subscriptions}/{device}")).EnsureSuccessStatusCode();
            Assert.False(await db.PushDevices.AnyAsync(d => d.UserId == owner));
        }
        finally
        {
            foreach (var id in ids)
            {
                await db.FinancialNotifications.Where(n => n.UserId == id).ExecuteDeleteAsync();
                await db.UserSessions.Where(s => s.UserId == id).ExecuteDeleteAsync();
                await db.Users.Where(u => u.Id == id).ExecuteDeleteAsync();
            }
        }
    }
}
