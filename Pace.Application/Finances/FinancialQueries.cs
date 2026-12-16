using System.Globalization;

namespace Pace.Application.Finances;

public sealed record IncomeSourceSummary(Guid IncomeId, string Label, string? SourceName, string IncomeAmount,
    string AllocatedSpent, string Remaining, string Currency, DateOnly IncomeDate, long ExpenseCount,
    string? Reserved = null, string? Unallocated = null);

public sealed record SourceQuery(string? Currency, int Page = 1, int PageSize = 20);

public sealed record HistoryQuery(string? Type, DateOnly? From, DateOnly? To, Guid? CategoryId, string? Currency,
    string? PaymentMethod, Guid? IncomeSourceId, string? Search, int Page = 1, int PageSize = 20);

public sealed record FinanceQuery(DateOnly? From, DateOnly? To, string? Currency);
public sealed record CategoryFinanceQuery(DateOnly? From, DateOnly? To, string? Currency, string? Type);
public sealed record TrendQuery(DateOnly? From, DateOnly? To, string? Currency, string? Interval);

public sealed record FinancialPage<T>(IReadOnlyList<T> Items, int Page, int PageSize, long TotalCount);
public sealed record TransactionCategory(Guid Id, string Name, string Icon, string Color, bool IsArchived);

public sealed record TransactionResponse(Guid Id, string Type, decimal Amount, string Currency, DateOnly TransactionDate,
    string PaymentMethod, string? Description, string? Notes, TransactionCategory Category, Guid? IncomeSourceId,
    string? IncomeSourceLabel, string? SourceName, DateTime CreatedAt, DateTime UpdatedAt,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    FundingReference? Funding = null);

public sealed record FinancialSummary(DateOnly From, DateOnly To, string Currency, string Timezone,
    string TotalIncome, string TotalExpenses, string NetRecordedAmount, long IncomeCount, long ExpenseCount,
    bool OtherCurrenciesPresent);
public sealed record CategoryFinancialSummary(string Currency, string Type, string Total,
    IReadOnlyList<CategoryFinancialItem> Items);
public sealed record CategoryFinancialItem(Guid CategoryId, string Name, string Icon, string Color, bool IsArchived,
    string Amount, decimal Percentage, long TransactionCount);
public sealed record FinancialTrends(DateOnly From, DateOnly To, string Currency, string Timezone, string Interval,
    IReadOnlyList<FinancialPeriod> Items);
public sealed record FinancialPeriod(DateOnly PeriodStart, DateOnly PeriodEnd, string TotalIncome,
    string TotalExpenses, string NetRecordedAmount);

public sealed record FinancialDateRange(DateOnly From, DateOnly To, string Currency, string Timezone);
public sealed record FinancialRead<T>(T? Value, string? ValidationError = null) where T : class;
public sealed record TransactionTotal(string Type, string Currency, decimal Amount, long Count);
public sealed record DateTransactionTotal(DateOnly Date, string Type, decimal Amount);
public sealed record CategoryTransactionTotal(TransactionCategory Category, decimal Amount, long Count);

public static class FinancialAmounts
{
    public static string Format(decimal amount) => amount.ToString("F2", CultureInfo.InvariantCulture);
}

public interface IIncomeSourceQueries
{
    Task<IncomeSourceSummary?> FindAsync(Guid owner, Guid id, CancellationToken cancellationToken);
    Task<FinancialPage<IncomeSourceSummary>> ListAsync(Guid owner, SourceQuery query, CancellationToken cancellationToken);
}

public interface IFinancialQueries
{
    Task<FinancialPage<TransactionResponse>> HistoryAsync(Guid owner, HistoryQuery query, CancellationToken token);
    Task<T> WithSnapshotAsync<T>(Guid owner, Func<string, string, Task<T>> read, CancellationToken token);
    Task<IReadOnlyList<TransactionTotal>> TotalsAsync(Guid owner, FinancialDateRange range, CancellationToken token);
    Task<IReadOnlyList<DateTransactionTotal>> DateTotalsAsync(Guid owner, FinancialDateRange range, CancellationToken token);
    Task<IReadOnlyList<CategoryTransactionTotal>> CategoryTotalsAsync(Guid owner, FinancialDateRange range, string type, CancellationToken token);
}
