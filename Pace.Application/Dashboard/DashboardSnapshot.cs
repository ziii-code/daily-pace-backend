using Pace.Application.Finances;
using Pace.Application.Budgets;
using Pace.Application.Savings;

namespace Pace.Application.Dashboard;

public sealed record DashboardSnapshot(
    DateTimeOffset AsOf, DateOnly LocalDate, string Timezone, string SummaryCurrency,
    IReadOnlyList<DashboardDaySpending> DayTotals, bool OtherCurrenciesPresent,
    IReadOnlyList<DashboardExpense> RecentExpenses, IncomeSourceSummary? SelectedIncomeSource = null,
    IReadOnlyList<AllowanceDay>? DailyAllowances = null, DashboardStreak? Streak = null,
    DashboardPaceScore? PaceScore = null, decimal IncomeToday = 0, decimal? BudgetSpentToday = null,
    BudgetResponse? ActiveBudget = null, RecordedFundsSummary? FundsSummary = null, SavingsOverview? Savings = null);

public sealed record RecordedFundsSummary(string OpeningFunds, string RecordedIncome, string Expenses,
    string RecordedNet, string SourceRemaining, string Reserved, string Unallocated,
    string UnassignedSpending, bool HasRecordedFunds);

public sealed record DashboardDaySpending(DateOnly Date, decimal Amount);

public sealed record DashboardExpense(
    Guid Id, DateOnly ExpenseDate, DateTime CreatedAt, decimal Amount, string Currency,
    string? Description, DashboardCategory Category, Guid? IncomeSourceId = null, FundingReference? Funding = null);

public sealed record DashboardCategory(Guid Id, string Name, string Icon, string Color, bool IsArchived);

public interface IDashboardSnapshotStore
{
    Task<DashboardSnapshot?> ReadAsync(Guid userId, Guid sessionId, DateTimeOffset asOf,
        CancellationToken cancellationToken, Guid? incomeSourceId = null);
}
