using System.Data;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Pace.Application.Budgets;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Infrastructure.Persistence;

internal sealed class SpendingPlanStore(PaceDbContext db) : ISpendingPlanStore
{
    public async Task<T> InSnapshotAsync<T>(Func<Task<T>> action, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var result = await action();
        await transaction.CommitAsync(token);
        return result;
    }

    public async Task<(string Currency, string Timezone)> PreferencesAsync(Guid owner, CancellationToken token)
    {
        var row = await db.UserPreferences.AsNoTracking().Where(row => row.UserId == owner)
            .Select(row => new { row.Currency, row.Timezone }).SingleOrDefaultAsync(token);
        return (row?.Currency ?? RegionalPreferences.DefaultCurrency, row?.Timezone ?? RegionalPreferences.DefaultTimezone);
    }

    public async Task<BudgetRows> ListBudgetsAsync(Guid owner, DateOnly? month, BudgetQuery query, CancellationToken token)
    {
        var rows = db.MonthlyBudgets.AsNoTracking().Where(row => row.UserId == owner);
        if (month is { } monthStart)
            rows = rows.Where(row => row.Month == monthStart);
        if (query.Currency is { } currency)
            rows = rows.Where(row => row.Currency == currency);
        var count = await rows.LongCountAsync(token);
        var items = await rows.OrderByDescending(row => row.Month).ThenByDescending(row => row.CreatedAt)
            .ThenByDescending(row => row.Id).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(token);
        return new(items, count);
    }

    public Task<MonthlyBudget?> FindBudgetAsync(Guid owner, Guid id, CancellationToken token) =>
        db.MonthlyBudgets.SingleOrDefaultAsync(row => row.UserId == owner && row.Id == id, token);

    public Task<MonthlyBudget?> FindSubmissionAsync(Guid owner, Guid submissionId, CancellationToken token) =>
        db.MonthlyBudgets.AsNoTracking().SingleOrDefaultAsync(row =>
            row.UserId == owner && row.ClientSubmissionId == submissionId, token);

    public Task<bool> HasUnarchivedBudgetAsync(Guid owner, DateOnly month, string currency, CancellationToken token) =>
        db.MonthlyBudgets.AnyAsync(row => row.UserId == owner && row.Month == month && row.Currency == currency &&
            row.ArchivedOn == null, token);

    public async Task<(SpendingPlanRevision? Current, SpendingPlanRevision? Pending)> SettingsAsync(Guid owner,
        DateOnly today, CancellationToken token)
    {
        var settings = db.SpendingPlanRevisions.AsNoTracking().Where(row => row.UserId == owner && row.BudgetId == null);
        var current = await settings.Where(row => row.EffectiveOn <= today).OrderByDescending(row => row.EffectiveOn)
            .ThenByDescending(row => row.Id).FirstOrDefaultAsync(token);
        var next = await settings.Where(row => row.EffectiveOn > today).OrderBy(row => row.EffectiveOn)
            .ThenByDescending(row => row.Id).FirstOrDefaultAsync(token);
        return (current, next);
    }

    public async Task<IReadOnlyList<SpendingPlanRevision>> RevisionsAsync(Guid owner, DateOnly through,
        IReadOnlyList<Guid> budgetIds, CancellationToken token)
    {
        if (budgetIds.Count == 0)
            return [];

        return await db.SpendingPlanRevisions.AsNoTracking()
            .Where(row => row.UserId == owner && row.EffectiveOn <= through && row.BudgetId.HasValue &&
                budgetIds.Contains(row.BudgetId.Value)).ToListAsync(token);
    }

    public async Task<IReadOnlyList<DailyRecordedExpense>> SpendingAsync(Guid owner, IReadOnlyList<DateOnly> months,
        CancellationToken token)
    {
        if (months.Count == 0)
            return [];

        var expense = Expression.Parameter(typeof(Expense), "expense");
        var savedDate = Expression.Property(expense, nameof(Expense.ExpenseDate));
        Expression? dates = null;
        foreach (var month in months)
        {
            var range = Expression.AndAlso(Expression.GreaterThanOrEqual(savedDate, Expression.Constant(month)),
                Expression.LessThanOrEqual(savedDate, Expression.Constant(AllowanceCalculator.MonthEnd(month))));
            dates = dates is null ? range : Expression.OrElse(dates, range);
        }
        var dateFilter = Expression.Lambda<Func<Expense, bool>>(dates!, expense);
        return await db.Expenses.AsNoTracking().Where(row => row.UserId == owner && row.DeletedAt == null)
            .Where(dateFilter).GroupBy(row => new { row.ExpenseDate, row.Currency })
            .Select(group => new DailyRecordedExpense(group.Key.ExpenseDate, group.Key.Currency, group.Sum(row => row.Amount)))
            .ToListAsync(token);
    }

    public async Task<PlanData> RangeAsync(Guid owner, DateOnly from, DateOnly to, CancellationToken token)
    {
        var firstMonth = AllowanceCalculator.MonthStart(from);
        var lastMonth = AllowanceCalculator.MonthStart(to);
        var budgets = await db.MonthlyBudgets.AsNoTracking()
            .Where(row => row.UserId == owner && row.Month >= firstMonth && row.Month <= lastMonth).ToListAsync(token);
        var revisions = (await RevisionsAsync(owner, to, budgets.Select(row => row.Id).ToArray(), token)).ToList();
        var settings = db.SpendingPlanRevisions.AsNoTracking().Where(row => row.UserId == owner && row.BudgetId == null);
        var prior = await settings.Where(row => row.EffectiveOn < firstMonth)
            .OrderByDescending(row => row.EffectiveOn).ThenByDescending(row => row.Id).FirstOrDefaultAsync(token);
        if (prior is not null)
            revisions.Add(prior);
        revisions.AddRange(await settings.Where(row => row.EffectiveOn >= firstMonth && row.EffectiveOn <= to).ToListAsync(token));
        var spending = await db.Expenses.AsNoTracking()
            .Where(row => row.UserId == owner && row.DeletedAt == null && row.ExpenseDate >= firstMonth && row.ExpenseDate <= to)
            .GroupBy(row => new { row.ExpenseDate, row.Currency, row.BudgetId })
            .Select(group => new DailyRecordedExpense(group.Key.ExpenseDate, group.Key.Currency, group.Sum(row => row.Amount),
                group.Key.BudgetId))
            .ToListAsync(token);
        return new(budgets, revisions, spending);
    }

    public void Add(MonthlyBudget budget) => db.MonthlyBudgets.Add(budget);
    public void Add(SpendingPlanRevision revision) => db.SpendingPlanRevisions.Add(revision);
    public Task SaveAsync(CancellationToken token) => db.SaveChangesAsync(token);
}
