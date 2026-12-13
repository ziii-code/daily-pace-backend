using System.Globalization;
using Pace.Application.Budgets;
using Pace.Domain.Entities;

namespace Pace.Application.Dashboard;

public static class FinancialNotificationRules
{
    public static IReadOnlyList<FinancialNotification> Evaluate(Guid owner, DateTime now, DateOnly today,
        NotificationSettings settings, PlanData plan, AllowanceDay allowance, DashboardStreak? streak)
    {
        var candidates = new List<FinancialNotification>();

        void Add(string kind, DateOnly period, string? currency = null, int? milestone = null, string? group = null)
        {
            var key = milestone is null ? FormattableString.Invariant($"{group ?? kind}:{period:yyyyMMdd}:{currency}")
                : FormattableString.Invariant($"{kind}:{milestone}");
            candidates.Add(new(Guid.NewGuid(), owner, kind, key, period, currency, milestone, now));
        }

        void AddLimit(string scope, DateOnly period, string currency, string status)
        {
            if (status == "approaching_limit" && settings.Allows(SpendingNotification.ApproachingLimitAlert))
                Add(scope + "_approaching", period, currency);
            if ((status == "limit_reached" || status == "over_limit") &&
                settings.Allows(SpendingNotification.OverspendingAlert))
                Add(scope + (status == "limit_reached" ? "_reached" : "_exceeded"), period, currency,
                    group: scope + "_limit");
        }

        if (decimal.Parse(allowance.Spent, CultureInfo.InvariantCulture) > 0 &&
            FinancialProgress.Pace(allowance) is { } pace)
        {
            AddLimit("daily", today, allowance.Currency, pace.Status);
            if (settings.Allows(SpendingNotification.RemainingBalanceReminder) && pace.Status == "on_track")
                Add("remaining_balance", today, allowance.Currency);
        }

        foreach (var budget in FinancialProgress.RegionalBudgetResults(plan, today))
            AddLimit("monthly", AllowanceCalculator.MonthStart(today), budget.Currency,
                FinancialProgress.Status(budget.Spent, budget.Limit));

        if (settings.Allows(SpendingNotification.SpendingStreakReminder) &&
            streak is { TodayQualified: true, Days: 3 or 7 or 14 or 30 or 60 or 90 })
            Add("streak_milestone", today, milestone: streak.Days);

        return candidates;
    }
}
