using System.Data;
using Microsoft.EntityFrameworkCore;
using Pace.Application.Finances;
using Pace.Application.Incomes;
using Pace.Application.Budgets;
using Pace.Application.Calendar;

namespace Pace.Infrastructure.Persistence;

internal sealed class IncomeSourceQueries(PaceDbContext database, IFundingStore funding,
    ISpendingPlanStore plans, UserCalendar calendar, TimeProvider clock) : IIncomeSourceQueries
{
    public async Task<IncomeSourceSummary?> FindAsync(Guid owner, Guid id, CancellationToken token)
    {
        var row = await Summaries(owner).SingleOrDefaultAsync(item => item.Id == id, token);
        return row is null ? null : await ToSummaryAsync(owner, row, token);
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
        var result = new List<IncomeSourceSummary>(page.Count);
        foreach (var row in page)
            result.Add(await ToSummaryAsync(owner, row, token));
        await transaction.CommitAsync(token);
        return new(result, query.Page, query.PageSize, count);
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
                (expense.IncomeSourceId == income.Id || database.MonthlyBudgets.Any(budget =>
                    budget.Id == expense.BudgetId && budget.IncomeSourceId == income.Id)) &&
                expense.DeletedAt == null).Sum(item => (decimal?)item.Amount) ?? 0m,
            Currency = income.Currency, Date = income.IncomeDate, CreatedAt = income.CreatedAt,
            Count = database.Expenses.LongCount(expense => expense.UserId == owner &&
                (expense.IncomeSourceId == income.Id || database.MonthlyBudgets.Any(budget =>
                    budget.Id == expense.BudgetId && budget.IncomeSourceId == income.Id)) && expense.DeletedAt == null)
        };

    private async Task<IncomeSourceSummary> ToSummaryAsync(Guid owner, SourceRow row, CancellationToken token)
    {
        var (_, timezone) = await plans.PreferencesAsync(owner, token);
        var today = calendar.LocalDateAt(clock.GetUtcNow(), timezone);
        var position = await funding.PositionAsync(owner, new("income", row.Id), today, token);
        return new(row.Id, IncomeSourceLabel.Format(row.Category, row.SourceName, row.Description), row.SourceName,
            FinancialAmounts.Format(row.Amount), FinancialAmounts.Format(row.Spent), FinancialAmounts.Format(row.Amount - row.Spent),
            row.Currency, row.Date, row.Count, FinancialAmounts.Format(position?.Reserved ?? 0),
            FinancialAmounts.Format(row.Amount - row.Spent - (position?.Reserved ?? 0)));
    }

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
