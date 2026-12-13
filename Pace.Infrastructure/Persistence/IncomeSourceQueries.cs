using System.Data;
using Microsoft.EntityFrameworkCore;
using Pace.Application.Finances;
using Pace.Application.Incomes;

namespace Pace.Infrastructure.Persistence;

internal sealed class IncomeSourceQueries(PaceDbContext database) : IIncomeSourceQueries
{
    public async Task<IncomeSourceSummary?> FindAsync(Guid owner, Guid id, CancellationToken token)
    {
        var row = await Summaries(owner).SingleOrDefaultAsync(item => item.Id == id, token);
        return row is null ? null : ToSummary(row);
    }

    public async Task<FinancialPage<IncomeSourceSummary>> ListAsync(Guid owner, SourceQuery query, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var records = Summaries(owner);
        if (query.Currency is { } currency)
            records = records.Where(item => item.Currency == currency);

        var count = await records.LongCountAsync(token);
        var page = await records.OrderByDescending(item => item.Date).ThenByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.Id).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(token);
        await transaction.CommitAsync(token);
        return new(page.Select(ToSummary).ToArray(), query.Page, query.PageSize, count);
    }

    private IQueryable<SourceRow> Summaries(Guid owner) =>
        from income in database.Incomes.AsNoTracking()
        join category in database.FinancialCategories.AsNoTracking() on income.CategoryId equals category.Id
        where income.UserId == owner && income.DeletedAt == null
        select new SourceRow
        {
            Id = income.Id, Category = category.Name, SourceName = income.SourceName, Description = income.Description,
            Amount = income.Amount,
            Spent = database.Expenses.Where(expense => expense.UserId == owner &&
                expense.IncomeSourceId == income.Id && expense.DeletedAt == null).Sum(item => (decimal?)item.Amount) ?? 0m,
            Currency = income.Currency, Date = income.IncomeDate, CreatedAt = income.CreatedAt,
            Count = database.Expenses.LongCount(expense => expense.UserId == owner &&
                expense.IncomeSourceId == income.Id && expense.DeletedAt == null)
        };

    private static IncomeSourceSummary ToSummary(SourceRow row) =>
        new(row.Id, IncomeSourceLabel.Format(row.Category, row.SourceName, row.Description), row.SourceName,
            FinancialAmounts.Format(row.Amount), FinancialAmounts.Format(row.Spent), FinancialAmounts.Format(row.Amount - row.Spent),
            row.Currency, row.Date, row.Count);

    private sealed class SourceRow
    {
        public Guid Id { get; init; }
        public string Category { get; init; } = "";
        public string? SourceName { get; init; }
        public string? Description { get; init; }
        public decimal Amount { get; init; }
        public decimal Spent { get; init; }
        public string Currency { get; init; } = "";
        public DateOnly Date { get; init; }
        public DateTime CreatedAt { get; init; }
        public long Count { get; init; }
    }
}
