using System.Globalization;
using Pace.Application.Accounts;

namespace Pace.Application.Dashboard;

public sealed record DashboardSummaryResponse(
    DateTime AsOf, DateOnly LocalDate, string Timezone, string SummaryCurrency, DashboardToday Today,
    DashboardStreak? Streak, DashboardPaceScore? PaceScore, IReadOnlyList<DashboardWeekDay> Week,
    IReadOnlyList<DashboardRecentExpense> RecentExpenses);

public sealed record DashboardToday(string Spent, bool OtherCurrenciesPresent, string? DailyLimit,
    string? Remaining, DashboardPace? Pace);
public sealed record DashboardPace(string Status, decimal UsedPercent, decimal TargetPercent);
public sealed record DashboardStreak(int Days, DateOnly ThroughDate);
public sealed record DashboardPaceScore(int Value, int Max);
public sealed record DashboardWeekDay(DateOnly Date, string Spent, string? DailyLimit);
public sealed record DashboardRecentExpense(Guid Id, string Amount, string Currency, DateOnly ExpenseDate,
    DateTime CreatedAt, string? Description, DashboardCategory Category);

public sealed class DashboardService(ICurrentUser current, IDashboardSnapshotStore snapshots, TimeProvider clock)
{
    public async Task<DashboardSummaryResponse?> GetSummaryAsync(CancellationToken cancellationToken)
    {
        if (current.UserId is not { } userId || current.SessionId is not { } sessionId)
            return null;

        var snapshot = await snapshots.ReadAsync(userId, sessionId, clock.GetUtcNow(), cancellationToken);
        if (snapshot is null)
            return null;

        var totals = snapshot.DayTotals.ToDictionary(day => day.Date, day => day.Amount);
        var week = Enumerable.Range(-6, 7).Select(offset =>
        {
            var date = snapshot.LocalDate.AddDays(offset);
            return new DashboardWeekDay(date, FormatMoney(totals.GetValueOrDefault(date)), null);
        }).ToArray();

        var today = new DashboardToday(week[^1].Spent, snapshot.OtherCurrenciesPresent, null, null, null);
        var recent = snapshot.RecentExpenses.Select(expense => new DashboardRecentExpense(expense.Id,
            FormatMoney(expense.Amount), expense.Currency, expense.ExpenseDate,
            DateTime.SpecifyKind(expense.CreatedAt, DateTimeKind.Utc), expense.Description, expense.Category)).ToArray();

        return new(snapshot.AsOf.UtcDateTime, snapshot.LocalDate, snapshot.Timezone, snapshot.SummaryCurrency,
            today, null, null, week, recent);
    }

    private static string FormatMoney(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);
}
