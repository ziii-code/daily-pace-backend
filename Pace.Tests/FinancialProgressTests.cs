using Pace.Application.Budgets;
using Pace.Application.Dashboard;
using Pace.Domain.Entities;

namespace Pace.Tests;

public sealed class FinancialProgressTests
{
    private static readonly DateOnly Today = new(2026, 12, 13);

    [Theory]
    [InlineData("79.99", "100.00", "on_track", "79.99")]
    [InlineData("79.999", "100.00", "on_track", "80")]
    [InlineData("80.00", "100.00", "approaching_limit", "80")]
    [InlineData("99.99", "100.00", "approaching_limit", "99.99")]
    [InlineData("100.00", "100.00", "limit_reached", "100")]
    [InlineData("100.01", "100.00", "over_limit", "100.01")]
    [InlineData("0.00", "0.00", "limit_reached", null)]
    [InlineData("0.01", "0.00", "over_limit", null)]
    [InlineData("2.00", null, null, null)]
    public void Pace_uses_exact_thresholds_and_handles_zero_limit(
        string spent, string? limit, string? status, string? expectedPercent)
    {
        var result = FinancialProgress.Pace(new(Today, "NGN", "manual", limit, null,
            limit, spent, null, null, false));
        Assert.Equal(status, result?.Status);
        Assert.Equal(expectedPercent is null ? (decimal?)null : decimal.Parse(expectedPercent,
            System.Globalization.CultureInfo.InvariantCulture), result?.UsedPercent);
    }

    [Fact]
    public void Streak_uses_distinct_saved_dates_and_keeps_yesterdays_run_until_today_closes()
    {
        var dates = new[] { Today.AddDays(-3), Today.AddDays(-2), Today.AddDays(-1), Today.AddDays(-1), Today.AddDays(1) };
        Assert.Equal(new DashboardStreak(3, Today.AddDays(-1), 3, false), FinancialProgress.Streak(dates, Today));
        Assert.Equal(new DashboardStreak(4, Today, 4, true), FinancialProgress.Streak([.. dates, Today], Today));
        Assert.Equal(new DashboardStreak(0, Today.AddDays(-1), 3, false), FinancialProgress.Streak(dates[..4], Today.AddDays(1)));
        Assert.Equal(new DashboardStreak(1, Today, 2, true), FinancialProgress.Streak([dates[0], dates[1], Today], Today));
        Assert.Null(FinancialProgress.Streak([], Today));
    }

    [Fact]
    public void Score_excludes_today_and_normalizes_weights_without_budgets()
    {
        var plan = new PlanData([], [], []);
        var dates = Enumerable.Range(0, 5).Select(offset => Today.AddDays(-offset)).ToHashSet();
        Assert.Null(FinancialProgress.Score(plan, dates, Today, Today.AddDays(-7), "NGN"));
        dates.Add(Today.AddDays(-5));
        Assert.Equal(new DashboardPaceScore(71, 100), FinancialProgress.Score(plan, dates, Today, Today.AddDays(-7), "NGN"));
        Assert.Null(FinancialProgress.Score(plan, dates, Today, Today.AddDays(-6), "NGN"));
    }

    [Fact]
    public void Financial_events_respect_preferences_periods_and_currency()
    {
        var owner = Guid.NewGuid();
        var month = AllowanceCalculator.MonthStart(Today);
        var budget = new MonthlyBudget(owner, Guid.NewGuid(), month, "USD", 100m, DateTime.UnixEpoch);
        var plan = new PlanData([budget], [SpendingPlanRevision.Budget(budget, month, 100m, 0m)],
            [new(Today, "USD", 81m), new(Today, "NGN", 1000m)]);
        var settings = new UserPreferences(owner, DateTime.UnixEpoch).GetNotifications() with
        {
            RemainingBalanceReminder = true
        };
        var allowance = new AllowanceDay(Today, "NGN", "manual", "150.00", "0.00", "150.00", "100.00",
            "50.00", null, false);
        var streak = new DashboardStreak(3, Today, 3, true);
        var events = FinancialNotificationRules.Evaluate(owner, DateTime.UnixEpoch, Today, settings, plan, allowance, streak);
        Assert.Equal(new[] { "remaining_balance", "monthly_approaching", "streak_milestone" }, events.Select(row => row.Kind));
        Assert.Equal((month, "USD"), (events[1].PeriodDate, events[1].Currency));
        Assert.Equal(3, events[2].Milestone);
        Assert.Empty(FinancialNotificationRules.Evaluate(owner, DateTime.UnixEpoch, Today,
            settings with { NotificationsEnabled = false }, plan, allowance, streak));
        Assert.DoesNotContain(FinancialNotificationRules.Evaluate(owner, DateTime.UnixEpoch, Today,
            settings with { ApproachingLimitAlert = false }, plan, allowance, streak), row => row.Kind == "monthly_approaching");

        var hit = FinancialNotificationRules.Evaluate(owner, DateTime.UnixEpoch, Today, settings, plan,
            allowance with { Spent = "150.00" }, null).First();
        var over = FinancialNotificationRules.Evaluate(owner, DateTime.UnixEpoch, Today, settings, plan,
            allowance with { Spent = "150.01" }, null).First();
        Assert.Equal(("daily_reached", "daily_exceeded"), (hit.Kind, over.Kind));
        Assert.Equal(hit.EventKey, over.EventKey);
    }
}
