using Microsoft.EntityFrameworkCore;
using Pace.Application.Budgets;
using Pace.Application.Finances;
using Pace.Application.Incomes;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence;

internal sealed class FundingStore(PaceDbContext db, ISpendingPlanStore plans) : IFundingStore
{
    private IQueryable<MonthlyBudget> Budgets(Guid owner, FundingSource source) =>
        db.MonthlyBudgets.AsNoTracking().Where(row => row.UserId == owner &&
            (source.Kind == "income" ? row.IncomeSourceId == source.Id : row.OpeningFundsId == source.Id));

    private IQueryable<Expense> Expenses(Guid owner, FundingSource source)
    {
        var budgets = Budgets(owner, source);
        return db.Expenses.AsNoTracking().Where(row => row.UserId == owner && row.DeletedAt == null &&
            ((source.Kind == "income" ? row.IncomeSourceId == source.Id : row.OpeningFundsId == source.Id) ||
             budgets.Any(budget => budget.Id == row.BudgetId)));
    }

    private Task<SourceRow?> ReadSourceAsync(Guid owner, FundingSource source, CancellationToken token) =>
        source.Kind switch
        {
            "income" => (from income in db.Incomes.AsNoTracking()
                         join category in db.FinancialCategories on income.CategoryId equals category.Id
                         where income.UserId == owner && income.Id == source.Id
                         select new SourceRow(category.Name, income.SourceName, income.Description, income.Currency,
                             income.IncomeDate, income.Amount, income.DeletedAt != null)).SingleOrDefaultAsync(token),
            "openingFunds" => db.OpeningFunds.AsNoTracking().Where(row => row.UserId == owner && row.Id == source.Id)
                .Select(row => new SourceRow(row.Label, null, null, row.Currency, row.EffectiveOn, row.Amount,
                    row.ArchivedAt != null)).SingleOrDefaultAsync(token),
            _ => Task.FromResult<SourceRow?>(null)
        };

    private static string Label(FundingSource source, SourceRow row) => source.Kind == "income"
        ? IncomeSourceLabel.Format(row.Label, row.Name, row.Description) : row.Label;

    public async Task<FundingPosition?> PositionAsync(Guid owner, FundingSource source, DateOnly today, CancellationToken token)
    {
        var row = await ReadSourceAsync(owner, source, token);
        if (row is null)
            return null;
        var spent = await Expenses(owner, source).Where(item => item.ExpenseDate <= today)
            .SumAsync(item => (decimal?)item.Amount, token) ?? 0m;
        var firstMonth = AllowanceCalculator.MonthStart(today);
        var budgets = await Budgets(owner, source).Where(item => item.ArchivedOn == null && item.Month >= firstMonth)
            .ToListAsync(token);
        var reserved = await ReservedAsync(owner, today, budgets, token);
        return new(source, Label(source, row), row.Currency, row.Date, row.Amount, spent, reserved, row.Archived);
    }

    public async Task<decimal> TotalReservedAsync(Guid owner, string currency, DateOnly today, CancellationToken token)
    {
        var month = AllowanceCalculator.MonthStart(today);
        var budgets = await db.MonthlyBudgets.AsNoTracking().Where(row => row.UserId == owner &&
            row.Currency == currency && row.Month >= month && row.ArchivedOn == null &&
            (row.IncomeSourceId != null || row.OpeningFundsId != null)).ToListAsync(token);
        return await ReservedAsync(owner, today, budgets, token);
    }

    private async Task<decimal> ReservedAsync(Guid owner, DateOnly today, IReadOnlyList<MonthlyBudget> budgets,
        CancellationToken token)
    {
        var ids = budgets.Select(item => item.Id).ToArray();
        if (ids.Length == 0)
            return 0;
        var revisions = await plans.RevisionsAsync(owner, DateOnly.MaxValue, ids, token);
        var spent = await db.Expenses.Where(row => row.UserId == owner && row.BudgetId.HasValue &&
                ids.Contains(row.BudgetId.Value) && row.DeletedAt == null && row.ExpenseDate <= today)
            .GroupBy(row => row.BudgetId!.Value).Select(group => new { Id = group.Key, Amount = group.Sum(row => row.Amount) })
            .ToDictionaryAsync(row => row.Id, row => row.Amount, token);
        var revisionsByBudget = revisions.ToLookup(row => row.BudgetId);
        var reserved = 0m;
        foreach (var budget in budgets)
            reserved += FundingRules.Reservation(budget, revisionsByBudget[budget.Id].ToArray(), today,
                spent.GetValueOrDefault(budget.Id));
        return reserved;
    }

    public async Task<bool> HasDependenciesAsync(Guid owner, FundingSource source, CancellationToken token) =>
        await Budgets(owner, source).AnyAsync(token) || await Expenses(owner, source).AnyAsync(token);

    public Task<bool> HasBudgetDependenciesAsync(Guid owner, FundingSource source, CancellationToken token) =>
        Budgets(owner, source).AnyAsync(token);

    public async Task<decimal> BudgetSpentAsync(Guid owner, Guid budgetId, DateOnly through, CancellationToken token) =>
        await db.Expenses.Where(row => row.UserId == owner && row.BudgetId == budgetId && row.DeletedAt == null &&
            row.ExpenseDate <= through).SumAsync(row => (decimal?)row.Amount, token) ?? 0m;

    public async Task<FundingReference?> DescribeExpenseAsync(Expense expense, CancellationToken token)
    {
        var budget = expense.BudgetId is { } id
            ? await plans.FindBudgetAsync(expense.UserId, id, token) : null;
        var source = budget is not null ? FundingRules.SourceOf(budget) : expense.IncomeSourceId is { } income
            ? new FundingSource("income", income) : expense.OpeningFundsId is { } opening ? new("openingFunds", opening) : null;
        if (source is null || await ReadSourceAsync(expense.UserId, source, token) is not { } row)
            return null;
        return new(budget is null ? "direct" : "budget", budget?.Id, budget?.Name, source, Label(source, row));
    }

    public async Task<bool> IsChargeableAsync(Guid owner, Guid budgetId, string currency, DateOnly date,
        DateOnly today, bool retain, CancellationToken token)
    {
        var budget = await plans.FindBudgetAsync(owner, budgetId, token);
        if (budget is null || budget.Currency != currency || FundingRules.SourceOf(budget) is not { } source ||
            AllowanceCalculator.MonthStart(date) != budget.Month || date >= budget.ArchivedOn ||
            (!retain && (budget.ArchivedOn.HasValue || budget.Month != AllowanceCalculator.MonthStart(today))))
            return false;
        var revisions = await plans.RevisionsAsync(owner, date, [budgetId], token);
        var row = await ReadSourceAsync(owner, source, token);
        return revisions.Count > 0 && row is { Archived: false } && row.Date <= date;
    }

    public Task<OpeningFunds?> OpeningAsync(Guid owner, Guid id, CancellationToken token) =>
        db.OpeningFunds.SingleOrDefaultAsync(row => row.UserId == owner && row.Id == id, token);

    public Task<OpeningFunds?> SubmissionAsync(Guid owner, Guid submission, CancellationToken token) =>
        db.OpeningFunds.SingleOrDefaultAsync(row => row.UserId == owner && row.ClientSubmissionId == submission, token);

    public async Task<FinancialPage<Guid>> OpeningIdsAsync(Guid owner, int page, int size, CancellationToken token)
    {
        var query = db.OpeningFunds.Where(row => row.UserId == owner);
        return new(await query.OrderByDescending(row => row.EffectiveOn).ThenByDescending(row => row.Id)
            .Skip((page - 1) * size).Take(size).Select(row => row.Id).ToListAsync(token), page, size,
            await query.LongCountAsync(token));
    }

    public void Add(OpeningFunds funds) => db.OpeningFunds.Add(funds);

    private sealed record SourceRow(string Label, string? Name, string? Description, string Currency,
        DateOnly Date, decimal Amount, bool Archived);
}
