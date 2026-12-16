using Pace.Application.Budgets;
using Pace.Domain.Entities;

namespace Pace.Application.Finances;

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record FundingSource(string Kind, Guid Id);
public sealed record FundingReference(string Mode, Guid? BudgetId, string? BudgetName, FundingSource? Source, string? SourceLabel);
public sealed record FundingBalance(FundingSource Source, string Label, string Currency, DateOnly EffectiveOn,
    string Amount, string Spent, string Remaining, string Reserved, string Unallocated, bool Archived);

public sealed record FundingPosition(FundingSource Source, string Label, string Currency, DateOnly EffectiveOn,
    decimal Amount, decimal Spent, decimal Reserved, bool Archived)
{
    public decimal Remaining => Amount - Spent;
    public decimal Unallocated => Remaining - Reserved;
    public FundingBalance Describe() => new(Source, Label, Currency, EffectiveOn, FinancialAmounts.Format(Amount),
        FinancialAmounts.Format(Spent), FinancialAmounts.Format(Remaining), FinancialAmounts.Format(Reserved),
        FinancialAmounts.Format(Unallocated), Archived);
}

public static class FundingRules
{
    public static FundingSource? SourceOf(MonthlyBudget budget) => budget.IncomeSourceId is { } income
        ? new("income", income) : budget.OpeningFundsId is { } opening ? new("openingFunds", opening) : null;

    public static decimal Reservation(MonthlyBudget budget, IReadOnlyList<SpendingPlanRevision> revisions,
        DateOnly today, decimal spent, decimal? replacement = null)
    {
        if (budget.ArchivedOn.HasValue || AllowanceCalculator.MonthEnd(budget.Month) < today)
            return 0;
        var current = AllowanceCalculator.Latest(revisions, today)?.Amount ?? 0;
        var pending = replacement ?? AllowanceCalculator.Latest(revisions, DateOnly.MaxValue)?.Amount ?? 0;
        return Math.Max(0, Math.Max(current, pending) - spent);
    }
}

public interface IFundingStore
{
    Task<FundingPosition?> PositionAsync(Guid owner, FundingSource source, DateOnly today, CancellationToken token);
    Task<bool> HasDependenciesAsync(Guid owner, FundingSource source, CancellationToken token);
    Task<bool> HasBudgetDependenciesAsync(Guid owner, FundingSource source, CancellationToken token);
    Task<decimal> BudgetSpentAsync(Guid owner, Guid budgetId, DateOnly through, CancellationToken token);
    Task<decimal> TotalReservedAsync(Guid owner, string currency, DateOnly today, CancellationToken token);
    Task<FundingReference?> DescribeExpenseAsync(Expense expense, CancellationToken token);
    Task<bool> IsChargeableAsync(Guid owner, Guid budgetId, string currency, DateOnly date, DateOnly today,
        bool retain, CancellationToken token);
    Task<OpeningFunds?> OpeningAsync(Guid owner, Guid id, CancellationToken token);
    Task<OpeningFunds?> SubmissionAsync(Guid owner, Guid submission, CancellationToken token);
    Task<FinancialPage<Guid>> OpeningIdsAsync(Guid owner, int page, int size, CancellationToken token);
    void Add(OpeningFunds funds);
}
