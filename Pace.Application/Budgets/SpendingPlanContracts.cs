using System.Text.Json.Serialization;
using Pace.Domain.Entities;
using Pace.Application.Finances;

namespace Pace.Application.Budgets;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateBudgetRequest([property: JsonRequired] Guid ClientSubmissionId,
    [property: JsonRequired] string Month, [property: JsonRequired] string Currency,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] decimal Amount)
{
    public string? Name { get; init; }
    public FundingSource? FundingSource { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateFundedBudgetRequest([property: JsonRequired] Guid ClientSubmissionId,
    [property: JsonRequired] string Month, [property: JsonRequired] string Currency,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] decimal Amount,
    [property: JsonRequired] string Name, [property: JsonRequired] FundingSource FundingSource);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateBudgetRequest(
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] decimal Amount);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SetAllowanceRequest([property: JsonRequired] string Mode, string? Currency,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] decimal? DailyAmount, bool RolloverEnabled = false);

public sealed record BudgetQuery(string? Month, string? Currency, int Page = 1, int PageSize = 20);
public sealed record BudgetPage(IReadOnlyList<BudgetResponse> Items, int Page, int PageSize, long TotalCount);

public sealed record BudgetResponse(Guid Id, string Month, string Currency, string Amount, string Spent,
    string Remaining, decimal UsedPercent, string Status, DateTime CreatedAt, DateTime UpdatedAt,
    DateOnly EffectiveOn, PendingBudgetAmount? Pending, DateOnly? ArchivedOn, string? Name = null,
    string FundingMode = "legacy", FundingBalance? Funding = null, string? Reserved = null);
public sealed record PendingBudgetAmount(string Amount, DateOnly EffectiveOn);

public sealed record AllowanceConfiguration(string Mode, string? Currency, string? DailyAmount, bool RolloverEnabled,
    DateOnly? EffectiveOn);
public sealed record AllowanceSettingsResponse(AllowanceConfiguration Current, AllowanceConfiguration? Pending);
public sealed record AllowanceHistory(IReadOnlyList<AllowanceDay> Items);
public sealed record AllowanceDay(DateOnly LocalDate, string Currency, string Mode, string? BaseAllowance,
    string? RolloverAmount, string? DailyLimit, string Spent, string? Remaining, decimal? UsedPercent, bool RolloverEnabled,
    string SpendingScope = "account", Guid? BudgetId = null);

public sealed record PlanData(IReadOnlyList<MonthlyBudget> Budgets, IReadOnlyList<SpendingPlanRevision> Revisions,
    IReadOnlyList<DailyRecordedExpense> Spending);
public sealed record DailyRecordedExpense(DateOnly Date, string Currency, decimal Amount, Guid? BudgetId = null);
public sealed record BudgetRows(IReadOnlyList<MonthlyBudget> Items, long Count);
public enum PlanStatus { Ok, Created, Missing, Unauthorized, Conflict, InvalidMonth, InvalidSettings, Unavailable, FundingUnavailable }
public sealed record PlanResult<T>(PlanStatus Status, T? Value = null) where T : class;

public interface ISpendingPlanStore
{
    Task<T> InSnapshotAsync<T>(Func<Task<T>> action, CancellationToken token);
    Task<(string Currency, string Timezone)> PreferencesAsync(Guid owner, CancellationToken token);
    Task<BudgetRows> ListBudgetsAsync(Guid owner, DateOnly? month, BudgetQuery query, CancellationToken token);
    Task<MonthlyBudget?> FindBudgetAsync(Guid owner, Guid id, CancellationToken token);
    Task<MonthlyBudget?> FindSubmissionAsync(Guid owner, Guid submissionId, CancellationToken token);
    Task<bool> HasUnarchivedBudgetAsync(Guid owner, DateOnly month, string currency, CancellationToken token);
    Task<(SpendingPlanRevision? Current, SpendingPlanRevision? Pending)> SettingsAsync(Guid owner, DateOnly today, CancellationToken token);
    Task<IReadOnlyList<SpendingPlanRevision>> RevisionsAsync(Guid owner, DateOnly through, IReadOnlyList<Guid> budgetIds,
        CancellationToken token);
    Task<IReadOnlyList<DailyRecordedExpense>> SpendingAsync(Guid owner, IReadOnlyList<DateOnly> months,
        CancellationToken token);
    Task<PlanData> RangeAsync(Guid owner, DateOnly from, DateOnly to, CancellationToken token);
    void Add(MonthlyBudget budget);
    void Add(SpendingPlanRevision revision);
    Task SaveAsync(CancellationToken token);
}
