using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;

namespace Pace.Tests;

public sealed class MySqlFinancialNotificationTests
{
    [RegistrationMySqlFact]
    public async Task Concurrent_workers_resume_overdue_checks_once_and_respect_local_midnight_and_preferences()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");

        var clock = new VerificationTestClock();
        // 23:59 New York, just before the spring transition day.
        clock.Advance(new DateTimeOffset(2026, 3, 8, 4, 59, 0, TimeSpan.Zero) - clock.GetUtcNow());
        var services = new ServiceCollection();
        services.AddInfrastructure(connection.ConnectionString);
        services.AddSingleton<TimeProvider>(clock);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var schedule = scope.ServiceProvider.GetRequiredService<FinancialNotificationSchedule>();
        var now = clock.GetUtcNow().UtcDateTime;
        var user = new User("Test", "Scheduler", null, $"{Guid.NewGuid():N}@example.invalid", "unused");
        user.VerifyEmail(now);
        var prefs = new UserPreferences(user.Id, now);
        prefs.SetTimezone("America/New_York", now);
        var inbox = db.FinancialNotifications.Where(n => n.UserId == user.Id);
        var settings = db.UserPreferences.Where(p => p.UserId == user.Id);
        async Task<bool> Run()
        {
            await using var worker = provider.CreateAsyncScope();
            return await worker.ServiceProvider.GetRequiredService<FinancialNotificationSchedule>()
                .RunDueAsync(user.Id, default);
        }

        try
        {
            db.Users.Add(user);
            db.UserPreferences.Add(prefs);
            var today = new DateOnly(2026, 3, 8);
            for (var i = 0; i < 3; i++)
                db.NoSpendDays.Add(new(user.Id, today.AddDays(-i), now));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            Assert.True(await Run());
            Assert.Empty(await inbox.ToListAsync());
            Assert.False(await Run());
            Assert.Equal(now.AddMinutes(1), (await settings.AsNoTracking().SingleAsync()).NextFinancialCheckUtc);

            clock.Advance(TimeSpan.FromMinutes(12));
            Assert.Contains(user.Id, await schedule.DueAsync(default));
            await schedule.RetryLaterAsync(user.Id, default);
            Assert.False(await Run());
            clock.Advance(TimeSpan.FromMinutes(5));
            var runs = await Task.WhenAll(Run(), Run(), Run());
            Assert.Single(runs, ran => ran);
            // A late failure from another worker must not replace a successful schedule.
            await schedule.RetryLaterAsync(user.Id, default);
            var alert = await inbox.SingleAsync();
            Assert.Equal("streak_milestone", alert.Kind);
            Assert.Equal(today, alert.PeriodDate);
            Assert.Equal(now.AddMinutes(1).AddHours(23),
                (await settings.AsNoTracking().SingleAsync()).NextFinancialCheckUtc);

            var changed = await settings.SingleAsync();
            changed.SetTimezone("Africa/Lagos", clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            Assert.True(await Run());
            Assert.Single(await inbox.ToListAsync());
            changed = await settings.SingleAsync();
            changed.SetNotifications(changed.GetNotifications() with { NotificationsEnabled = false }, now);
            await db.SaveChangesAsync();
            Assert.False(await Run());
            Assert.DoesNotContain(user.Id, await schedule.DueAsync(default));
        }
        finally
        {
            await inbox.ExecuteDeleteAsync();
            await db.NoSpendDays.Where(d => d.UserId == user.Id).ExecuteDeleteAsync();
            await db.Users.Where(u => u.Id == user.Id).ExecuteDeleteAsync();
        }
    }
}
