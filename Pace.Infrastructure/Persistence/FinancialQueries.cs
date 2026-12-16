using System.Data;
using Microsoft.EntityFrameworkCore;
using Pace.Application.Finances;
using Pace.Application.Incomes;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Infrastructure.Persistence;

internal sealed class FinancialQueries(PaceDbContext database) : IFinancialQueries
{
    public async Task<T> WithSnapshotAsync<T>(Guid owner, Func<string, string, Task<T>> read, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var preferences = await database.UserPreferences.AsNoTracking().Where(row => row.UserId == owner)
            .Select(row => new { row.Currency, row.Timezone }).SingleOrDefaultAsync(token);
        var result = await read(preferences?.Currency ?? RegionalPreferences.DefaultCurrency,
            preferences?.Timezone ?? RegionalPreferences.DefaultTimezone);
        await transaction.CommitAsync(token);
        return result;
    }

    public async Task<FinancialPage<TransactionResponse>> HistoryAsync(Guid owner, HistoryQuery query, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var entries = Rows(owner, query.Type, query.From, query.To, includeFunding: true);
        if (query.CategoryId is { } categoryId)
            entries = entries.Where(row => row.CategoryId == categoryId);
        if (query.Currency is { } currency)
            entries = entries.Where(row => row.Currency == currency);
        if (query.PaymentMethod is { } payment)
            entries = entries.Where(row => row.PaymentMethod == payment);
        if (query.IncomeSourceId is { } sourceId)
            entries = entries.Where(row => row.IncomeSourceId == sourceId);

        var history = from entry in entries
                      join source in database.Incomes.AsNoTracking().Where(row => row.UserId == owner)
                          on entry.IncomeSourceId equals (Guid?)source.Id into sources
                      from source in sources.DefaultIfEmpty()
                      select new { Entry = entry, Source = source };
        if (query.Search is { } search)
            history = history.Where(row => (row.Entry.Description != null && row.Entry.Description.Contains(search)) ||
                (row.Entry.Notes != null && row.Entry.Notes.Contains(search)) ||
                (row.Entry.SourceName != null && row.Entry.SourceName.Contains(search)) ||
                (row.Source != null && row.Source.SourceName != null && row.Source.SourceName.Contains(search)));

        var total = await history.LongCountAsync(token);
        var page = await (from row in history
                          join category in database.FinancialCategories.AsNoTracking() on row.Entry.CategoryId equals category.Id
                          join sourceCategory in database.FinancialCategories.AsNoTracking() on
                              (row.Source == null ? (Guid?)null : row.Source.CategoryId) equals (Guid?)sourceCategory.Id into sourceCategories
                          from sourceCategory in sourceCategories.DefaultIfEmpty()
                          join opening in database.OpeningFunds.AsNoTracking().Where(item => item.UserId == owner) on
                              row.Entry.OpeningFundsId equals (Guid?)opening.Id into openingSources
                          from opening in openingSources.DefaultIfEmpty()
                          orderby row.Entry.TransactionDate descending, row.Entry.CreatedAt descending, row.Entry.Type, row.Entry.Id descending
                          select new
                          {
                              row.Entry, Category = new TransactionCategory(category.Id, category.Name, category.Icon, category.Color, category.IsArchived),
                              SourceCategory = sourceCategory == null ? null : sourceCategory.Name,
                              AllocatedSourceName = row.Source == null ? null : row.Source.SourceName,
                              AllocatedDescription = row.Source == null ? null : row.Source.Description,
                              OpeningLabel = opening == null ? null : opening.Label
                          }).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(token);

        await transaction.CommitAsync(token);
        return new(page.Select(row => new TransactionResponse(row.Entry.Id, row.Entry.Type, row.Entry.Amount,
            row.Entry.Currency, row.Entry.TransactionDate, row.Entry.PaymentMethod, row.Entry.Description, row.Entry.Notes,
            row.Category, row.Entry.IncomeSourceId, row.SourceCategory is null ? null :
                IncomeSourceLabel.Format(row.SourceCategory, row.AllocatedSourceName, row.AllocatedDescription),
            row.Entry.SourceName, Utc(row.Entry.CreatedAt), Utc(row.Entry.UpdatedAt),
            DescribeFunding(row.Entry, row.OpeningLabel, row.SourceCategory is null ? null :
                IncomeSourceLabel.Format(row.SourceCategory, row.AllocatedSourceName, row.AllocatedDescription)))).ToArray(),
            query.Page, query.PageSize, total);
    }

    public async Task<IReadOnlyList<TransactionTotal>> TotalsAsync(Guid owner, FinancialDateRange range, CancellationToken token) =>
        await Rows(owner, null, range.From, range.To)
            .GroupBy(row => new { row.Type, row.Currency })
            .Select(group => new TransactionTotal(group.Key.Type, group.Key.Currency,
                group.Sum(row => row.Amount), group.LongCount())).ToListAsync(token);

    public async Task<IReadOnlyList<DateTransactionTotal>> DateTotalsAsync(Guid owner, FinancialDateRange range, CancellationToken token) =>
        await Rows(owner, null, range.From, range.To).Where(row => row.Currency == range.Currency)
            .GroupBy(row => new { row.TransactionDate, row.Type })
            .Select(group => new DateTransactionTotal(group.Key.TransactionDate, group.Key.Type,
                group.Sum(row => row.Amount))).ToListAsync(token);

    public async Task<IReadOnlyList<CategoryTransactionTotal>> CategoryTotalsAsync(Guid owner, FinancialDateRange range,
        string type, CancellationToken token)
    {
        var totals = Rows(owner, type, range.From, range.To).Where(row => row.Currency == range.Currency)
            .GroupBy(row => row.CategoryId)
            .Select(group => new { Id = group.Key, Amount = group.Sum(row => row.Amount), Count = group.LongCount() });
        return await (from total in totals
                      join category in database.FinancialCategories.AsNoTracking() on total.Id equals category.Id
                      orderby total.Amount descending, total.Id
                      select new CategoryTransactionTotal(
                          new(category.Id, category.Name, category.Icon, category.Color, category.IsArchived),
                          total.Amount, total.Count)).ToListAsync(token);
    }

    private IQueryable<TransactionRow> Rows(Guid owner, string? type, DateOnly? from, DateOnly? to, bool includeFunding = false)
    {
        var incomes = database.Incomes.AsNoTracking().Where(row => row.UserId == owner && row.DeletedAt == null &&
            (from == null || row.IncomeDate >= from) && (to == null || row.IncomeDate <= to))
            .Select(row => new TransactionRow
            {
                Id = row.Id, Type = FinancialCategory.Income, Amount = row.Amount, Currency = row.Currency,
                TransactionDate = row.IncomeDate, PaymentMethod = row.PaymentMethod, Description = row.Description,
                Notes = row.Notes, CategoryId = row.CategoryId, IncomeSourceId = null, SourceName = row.SourceName,
                OpeningFundsId = null, BudgetId = null, BudgetName = null,
                CreatedAt = row.CreatedAt, UpdatedAt = row.UpdatedAt
            });
        var expenses = database.Expenses.AsNoTracking().Where(row => row.UserId == owner && row.DeletedAt == null &&
            (from == null || row.ExpenseDate >= from) && (to == null || row.ExpenseDate <= to))
            .Select(row => new TransactionRow
            {
                Id = row.Id, Type = FinancialCategory.Expense, Amount = row.Amount, Currency = row.Currency,
                TransactionDate = row.ExpenseDate, PaymentMethod = row.PaymentMethod, Description = row.Description,
                Notes = row.Notes, CategoryId = row.CategoryId, SourceName = null,
                IncomeSourceId = row.IncomeSourceId ?? (includeFunding ? database.MonthlyBudgets
                    .Where(budget => budget.Id == row.BudgetId).Select(budget => budget.IncomeSourceId).FirstOrDefault() : null),
                OpeningFundsId = row.OpeningFundsId ?? (includeFunding ? database.MonthlyBudgets
                    .Where(budget => budget.Id == row.BudgetId).Select(budget => budget.OpeningFundsId).FirstOrDefault() : null),
                BudgetId = row.BudgetId,
                BudgetName = includeFunding ? database.MonthlyBudgets.Where(budget => budget.Id == row.BudgetId)
                    .Select(budget => budget.Name).FirstOrDefault() : null,
                CreatedAt = row.CreatedAt, UpdatedAt = row.UpdatedAt
            });
        return type switch
        {
            FinancialCategory.Income => incomes,
            FinancialCategory.Expense => expenses,
            _ => incomes.Concat(expenses)
        };
    }

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static FundingReference? DescribeFunding(TransactionRow row, string? openingLabel, string? incomeLabel)
    {
        var source = row.IncomeSourceId is { } income ? new FundingSource("income", income) :
            row.OpeningFundsId is { } opening ? new("openingFunds", opening) : null;
        return source is null ? null : new(row.BudgetId is null ? "direct" : "budget", row.BudgetId,
            row.BudgetName, source, incomeLabel ?? openingLabel);
    }

    private sealed class TransactionRow
    {
        public Guid Id { get; init; }
        public string Type { get; init; } = "";
        public decimal Amount { get; init; }
        public string Currency { get; init; } = "";
        public DateOnly TransactionDate { get; init; }
        public string PaymentMethod { get; init; } = "";
        public string? Description { get; init; }
        public string? Notes { get; init; }
        public Guid CategoryId { get; init; }
        public Guid? IncomeSourceId { get; init; }
        public Guid? OpeningFundsId { get; init; }
        public Guid? BudgetId { get; init; }
        public string? BudgetName { get; init; }
        public string? SourceName { get; init; }
        public DateTime CreatedAt { get; init; }
        public DateTime UpdatedAt { get; init; }
    }
}
