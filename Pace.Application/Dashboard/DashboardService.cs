using System.Globalization;
using Pace.Application.Accounts;
using Pace.Application.Finances;
using Pace.Application.Savings;

namespace Pace.Application.Dashboard;

public sealed record DashboardSummaryResponse(
    DateTime AsOf, DateOnly LocalDate, string Timezone, string SummaryCurrency, DashboardToday Today,
    DashboardStreak? Streak, DashboardPaceScore? PaceScore, IReadOnlyList<DashboardWeekDay> Week,
    IReadOnlyList<DashboardRecentExpense> RecentExpenses, IncomeSourceSummary? SelectedIncomeSource,
    Pace.Application.Budgets.BudgetResponse? ActiveBudget = null, RecordedFundsSummary? FundsSummary = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    SavingsOverview? Savings = null);

public sealed record DashboardToday(string Spent, bool OtherCurrenciesPresent, string? DailyLimit,
    string? Remaining, DashboardPace? Pace, string? IncomeReceived = null, string? BudgetSpent = null,
    string? OutsideBudgetSpent = null, string? SpentTowardLimit = null, string? SpendingScope = null,
    DashboardPace? ScopedPace = null);
public sealed record DashboardPace(string Status, decimal? UsedPercent, decimal TargetPercent);
public sealed record DashboardStreak(int Days, DateOnly ThroughDate, int LongestDays = 0, bool TodayQualified = false);
public sealed record DashboardPaceScore(int Value, int Max);
public sealed record DashboardWeekDay(DateOnly Date, string Spent, string? DailyLimit);
public sealed record DashboardRecentExpense(Guid Id, string Amount, string Currency, DateOnly ExpenseDate,
    DateTime CreatedAt, string? Description, DashboardCategory Category, Guid? IncomeSourceId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    FundingReference? Funding = null);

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
        var pace = FinancialProgress.Pace(allowance);
        var fundedScope = allowance?.SpendingScope == "budget";
        var today = new DashboardToday(week[^1].Spent, snapshot.OtherCurrenciesPresent, allowance?.DailyLimit,
            allowance?.Remaining, fundedScope ? null : pace, FormatMoney(snapshot.IncomeToday),
            snapshot.BudgetSpentToday is { } budgetSpent ? FormatMoney(budgetSpent) : null,
            FormatMoney(totals.GetValueOrDefault(snapshot.LocalDate) - (snapshot.BudgetSpentToday ?? 0)),
            allowance?.DailyLimit is null ? null : allowance.Spent, allowance?.SpendingScope, fundedScope ? pace : null);
        var recent = snapshot.RecentExpenses.Select(expense => new DashboardRecentExpense(expense.Id,
            FormatMoney(expense.Amount), expense.Currency, expense.ExpenseDate,
            DateTime.SpecifyKind(expense.CreatedAt, DateTimeKind.Utc), expense.Description, expense.Category,
            expense.IncomeSourceId, expense.Funding)).ToArray();

        return new(snapshot.AsOf.UtcDateTime, snapshot.LocalDate, snapshot.Timezone, snapshot.SummaryCurrency,
            today, snapshot.Streak, snapshot.PaceScore, week, recent, snapshot.SelectedIncomeSource,
            snapshot.ActiveBudget, snapshot.FundsSummary, snapshot.Savings);
    }

    private static string FormatMoney(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);
}
