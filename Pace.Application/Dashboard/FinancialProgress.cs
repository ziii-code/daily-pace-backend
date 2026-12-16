using System.Globalization;
using Pace.Application.Budgets;
using Pace.Domain.Entities;

namespace Pace.Application.Dashboard;

public static class FinancialProgress
{
    public static readonly IReadOnlyList<string> Statuses = Array.AsReadOnly(
        new[] { "on_track", "approaching_limit", "limit_reached", "over_limit" });

    public static DashboardPace? Pace(AllowanceDay? day)
    {
        if (day?.DailyLimit is not { } amount)
            return null;

        var limit = Money(amount);
        var spent = Money(day.Spent);
        return new(Status(spent, limit), limit == 0 ? null : AllowanceCalculator.Percent(spent, limit), 100);
    }

    public static string Status(decimal spent, decimal limit) => spent > limit ? Statuses[3] :
        spent == limit ? Statuses[2] : spent >= limit * 0.8m ? Statuses[1] : Statuses[0];

    public static DashboardStreak? Streak(IEnumerable<DateOnly> dates, DateOnly today)
    {
        var run = 0;
        var longest = 0;
        DateOnly? last = null;
        foreach (var day in dates.Where(day => day <= today).Distinct().Order())
        {
            run = last is { } prior && day.DayNumber == prior.DayNumber + 1 ? run + 1 : 1;
            longest = Math.Max(run, longest);
            last = day;
        }

        return last is { } through
            ? new(today.DayNumber - through.DayNumber <= 1 ? run : 0, through, longest, through == today)
            : null;
    }

    public static DashboardPaceScore? Score(PlanData plan, IReadOnlySet<DateOnly> tracked, DateOnly today,
        DateOnly accountDate, string preferredCurrency)
    {
        var end = today.AddDays(-1);
        var start = today.AddDays(-28);
        if (accountDate > start)
            start = accountDate;

        var numberOfDays = end.DayNumber - start.DayNumber + 1;
        var trackedDays = tracked.Where(day => day >= start && day <= end).ToHashSet();
        if (numberOfDays < 7 || trackedDays.Count < 5)
            return null;

        var habits = Streak(trackedDays, end)?.LongestDays ?? 0;
        var weighted = 55m * trackedDays.Count / numberOfDays + 15m * Math.Min(habits, 7) / 7;
        var weights = 70;

        var allowances = AllowanceCalculator.Calculate(plan, start, end, preferredCurrency)
            .Where(day => trackedDays.Contains(day.LocalDate) && day.DailyLimit is not null).ToArray();
        if (allowances.Length > 0)
        {
            weighted += 20m * allowances.Count(day => Money(day.Spent) <= Money(day.DailyLimit!)) / allowances.Length;
            weights += 20;
        }

        var lastMonthEnd = AllowanceCalculator.MonthStart(today).AddDays(-1);
        var lastMonthStart = AllowanceCalculator.MonthStart(lastMonthEnd);
        var monthly = tracked.Any(day => day >= lastMonthStart && day <= lastMonthEnd)
            ? RegionalBudgetResults(plan, lastMonthEnd).ToArray() : [];
        if (monthly.Length > 0)
        {
            weighted += 10m * monthly.Count(item => item.Spent <= item.Limit) / monthly.Length;
            weights += 10;
        }

        return new((int)decimal.Round(weighted * 100 / weights, 0, MidpointRounding.AwayFromZero), 100);
    }

    public static IEnumerable<(string Currency, decimal Spent, decimal Limit)> RegionalBudgetResults(
        PlanData plan, DateOnly date)
    {
        var month = AllowanceCalculator.MonthStart(date);
        foreach (var currency in plan.Budgets.Where(row => row.Month == month).Select(row => row.Currency).Distinct())
        {
            var (budget, revision) = AllowanceCalculator.ApplicableBudget(plan, date, currency);
            if (revision?.Amount is { } amount)
                yield return (currency, plan.Spending.Where(row => row.Date >= month && row.Date <= date &&
                    row.Currency == currency && (budget?.IsFunded != true || row.BudgetId == budget.Id)).Sum(row => row.Amount), amount);
        }
    }

    private static decimal Money(string amount) => decimal.Parse(amount, CultureInfo.InvariantCulture);
}
