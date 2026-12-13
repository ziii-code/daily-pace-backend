using System.Globalization;
using Pace.Application.Accounts;
using Pace.Application.Finances;

namespace Pace.Application.Dashboard;

public sealed record DashboardSummaryResponse(
    DateTime AsOf, DateOnly LocalDate, string Timezone, string SummaryCurrency, DashboardToday Today,
    DashboardStreak? Streak, DashboardPaceScore? PaceScore, IReadOnlyList<DashboardWeekDay> Week,
    IReadOnlyList<DashboardRecentExpense> RecentExpenses, IncomeSourceSummary? SelectedIncomeSource);

public sealed record DashboardToday(string Spent, bool OtherCurrenciesPresent, string? DailyLimit,
    string? Remaining, DashboardPace? Pace);
public sealed record DashboardPace(string Status, decimal? UsedPercent, decimal TargetPercent);
public sealed record DashboardStreak(int Days, DateOnly ThroughDate, int LongestDays = 0, bool TodayQualified = false);
public sealed record DashboardPaceScore(int Value, int Max);
public sealed record DashboardWeekDay(DateOnly Date, string Spent, string? DailyLimit);
public sealed record DashboardRecentExpense(Guid Id, string Amount, string Currency, DateOnly ExpenseDate,
    DateTime CreatedAt, string? Description, DashboardCategory Category, Guid? IncomeSourceId);

public sealed class DashboardService(ICurrentUser current, IDashboardSnapshotStore snapshots, TimeProvider clock)
{
    public async Task<DashboardSummaryResponse?> GetSummaryAsync(CancellationToken cancellationToken, Guid? incomeSourceId = null)
    {
        if (current.UserId is not { } userId || current.SessionId is not { } sessionId)
            return null;

        var snapshot = await snapshots.ReadAsync(userId, sessionId, clock.GetUtcNow(), cancellationToken, incomeSourceId);
        if (snapshot is null)
            return null;

        var totals = snapshot.DayTotals.ToDictionary(day => day.Date, day => day.Amount);
        var limits = snapshot.DailyAllowances?.ToDictionary(day => day.LocalDate, day => day.DailyLimit);
        var week = Enumerable.Range(-6, 7).Select(offset =>
        {
            var date = snapshot.LocalDate.AddDays(offset);
            return new DashboardWeekDay(date, FormatMoney(totals.GetValueOrDefault(date)), limits?.GetValueOrDefault(date));
        }).ToArray();

        var allowance = snapshot.DailyAllowances?.LastOrDefault();
        var today = new DashboardToday(week[^1].Spent, snapshot.OtherCurrenciesPresent, allowance?.DailyLimit,
            allowance?.Remaining, FinancialProgress.Pace(allowance));
        var recent = snapshot.RecentExpenses.Select(expense => new DashboardRecentExpense(expense.Id,
            FormatMoney(expense.Amount), expense.Currency, expense.ExpenseDate,
            DateTime.SpecifyKind(expense.CreatedAt, DateTimeKind.Utc), expense.Description, expense.Category,
            expense.IncomeSourceId)).ToArray();

        return new(snapshot.AsOf.UtcDateTime, snapshot.LocalDate, snapshot.Timezone, snapshot.SummaryCurrency,
            today, snapshot.Streak, snapshot.PaceScore, week, recent, snapshot.SelectedIncomeSource);
    }

    private static string FormatMoney(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);
}
