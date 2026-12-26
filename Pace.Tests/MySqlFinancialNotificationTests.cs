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
        prefs.SetNotifications(prefs.GetNotifications() with { EndOfDaySummary = false, WeeklySpendingReport = false }, now);
        prefs.SetSchedule(new() { IncomeReminder = false, ExpenseReminder = false, FinancialCheckIn = false }, now);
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

    [RegistrationMySqlFact]
    public async Task Scheduled_prompts_survive_transactions_and_savings_follow_period_outcomes()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");
        var clock = new VerificationTestClock();
        var services = new ServiceCollection();
        services.AddInfrastructure(connection.ConnectionString);
        services.AddSingleton<TimeProvider>(clock);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var worker = scope.ServiceProvider.GetRequiredService<FinancialNotificationSchedule>();
        var today = new DateOnly(2026, 12, 13); // Sunday, Lagos (UTC+1)
        var yesterday = today.AddDays(-1);
        var now = today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var user = new User("Daily", "Test", null, $"{Guid.NewGuid():N}@example.invalid", "unused");
        user.VerifyEmail(now);
        var owner = user.Id;
        var inbox = db.FinancialNotifications.AsNoTracking().Where(n => n.UserId == owner);

        SavingsPlan Plan(string frequency = "daily")
        {
            var plan = new SavingsPlan(owner, Guid.NewGuid(), new byte[32], "general", "Test", "NGN",
                null, null, 10, yesterday, frequency, 0, new(17, 30), now);
            db.SavingsPlans.Add(plan);
            return plan;
        }

        async Task Run(int hour, int minute = 0)
        {
            var utc = new DateTimeOffset(2026, 12, 13, hour, minute, 0, TimeSpan.FromHours(1));
            clock.Advance(utc - clock.GetUtcNow());
            Assert.True(await worker.RunDueAsync(owner, default));
            Assert.False(await worker.RunDueAsync(owner, default));
        }

        try
        {
            db.Users.Add(user);
            db.UserPreferences.Add(new(owner, now));
            var categories = await db.FinancialCategories.Where(c => c.IsSystem).ToListAsync();
            var income = categories.First(c => c.Type == FinancialCategory.Income).Id;
            var expense = categories.First(c => c.Type == FinancialCategory.Expense).Id;
            db.Incomes.Add(new(owner, Guid.NewGuid(), new byte[32], "NGN", new(income, 100, today, "cash", null, null), now));
            db.Expenses.Add(new(owner, Guid.NewGuid(), new byte[32], "NGN", new(expense, 30, today, "cash", null, null), now));
            db.Expenses.Add(new(owner, Guid.NewGuid(), new byte[32], "USD", new(expense, 50, today, "cash", null, null), now));
            var partial = Plan();
            var missed = Plan();
            var fulfilled = Plan();
            var flexible = Plan("flexible");
            db.SavingsContributions.Add(new(partial, Guid.NewGuid(), new byte[32], 4, yesterday, null, now));
            db.SavingsContributions.Add(new(fulfilled, Guid.NewGuid(), new byte[32], 10, yesterday, null, now));
            db.SavingsContributions.Add(new(fulfilled, Guid.NewGuid(), new byte[32], 10, today, null, now));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            await Run(8);
            Assert.Empty(await inbox.ToListAsync());
            await Run(9);
            Assert.Equal(missed.Id, (await inbox.SingleAsync(n => n.Kind == "savings_missed")).SavingsPlanId);
            Assert.Equal(partial.Id, (await inbox.SingleAsync(n => n.Kind == "savings_partial")).SavingsPlanId);
            await Run(12);
            Assert.Single(await inbox.Where(n => n.Kind == "income_reminder").ToListAsync());
            await Run(16);
            Assert.Single(await inbox.Where(n => n.Kind == "expense_reminder").ToListAsync());
            await Run(17, 30);
            Assert.Equal(2, await inbox.CountAsync(n => n.Kind == "savings_reminder"));
            Assert.False(await inbox.AnyAsync(n => n.SavingsPlanId == flexible.Id || n.SavingsPlanId == fulfilled.Id));
            await Run(20);
            Assert.Single(await inbox.Where(n => n.Kind == "financial_check_in").ToListAsync());
            await Run(21);
            Assert.Equal(new NotificationSummary(today, today, "100.00", "30.00", "70.00", "10.00"),
                (await inbox.SingleAsync(n => n.Kind == "end_of_day_summary")).Summary);
            Assert.Equal(new NotificationSummary(today.AddDays(-6), today, "100.00", "30.00", "70.00", "24.00"),
                (await inbox.SingleAsync(n => n.Kind == "weekly_summary")).Summary);
            Assert.Equal(9, await inbox.CountAsync());

            var settings = await db.UserPreferences.SingleAsync(p => p.UserId == owner);
            settings.SetSchedule(new()
            {
                IncomeTime = "07:15", ExpenseReminder = false, CheckInTime = "08:30",
                MissedContributionAlert = false
            }, clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Run(22);
            Assert.Equal(9, await inbox.CountAsync());
            clock.Advance(TimeSpan.FromHours(2));
            Assert.True(await worker.RunDueAsync(owner, default));
            var next = await db.UserPreferences.Where(p => p.UserId == owner)
                .Select(p => p.NextFinancialCheckUtc).SingleAsync();
            Assert.Equal(now.AddDays(1).AddHours(6).AddMinutes(15), next);
            clock.Advance(TimeSpan.FromHours(7.25));
            Assert.True(await worker.RunDueAsync(owner, default));
            var tomorrow = today.AddDays(1);
            var prompts = inbox.Where(n => n.PeriodDate == tomorrow);
            Assert.Equal("income_reminder", (await prompts.SingleAsync()).Kind);
            clock.Advance(TimeSpan.FromHours(9));
            Assert.True(await worker.RunDueAsync(owner, default));
            Assert.True(await prompts.AnyAsync(n => n.Kind == "financial_check_in"));
            Assert.False(await prompts.AnyAsync(n => n.Kind == "expense_reminder"));
            Assert.False(await inbox.AnyAsync(n => n.PeriodDate == today && n.Kind == "savings_missed"));
        }
        finally
        {
            await inbox.ExecuteDeleteAsync();
            await db.SavingsContributions.Where(c => c.UserId == owner).ExecuteDeleteAsync();
            await db.SavingsPlans.Where(p => p.UserId == owner).ExecuteDeleteAsync();
            await db.Expenses.Where(e => e.UserId == owner).ExecuteDeleteAsync();
            await db.Incomes.Where(i => i.UserId == owner).ExecuteDeleteAsync();
            await db.Users.Where(u => u.Id == owner).ExecuteDeleteAsync();
        }
    }
}
