using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using Pace.Application.Expenses;
using Pace.Application.Finances;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Infrastructure.Persistence;

internal sealed class ExpenseStore(PaceDbContext database, IFundingStore funding) : IExpenseStore
{
    public async Task<ExpensePage> ListAsync(Guid owner, ExpenseQuery query, CancellationToken token)
    {
        var records = Visible(owner).AsNoTracking();
        if (query.From is { } from)
            records = records.Where(expense => expense.ExpenseDate >= from);
        if (query.To is { } to)
            records = records.Where(expense => expense.ExpenseDate <= to);
        if (query.CategoryId is { } categoryId)
            records = records.Where(expense => expense.CategoryId == categoryId);
        if (query.Currency is { } currency)
            records = records.Where(expense => expense.Currency == currency);
        if (query.PaymentMethod is { } paymentMethod)
            records = records.Where(expense => expense.PaymentMethod == paymentMethod);
        if (query.Search is { } search)
            records = records.Where(expense => (expense.Description != null && expense.Description.Contains(search)) ||
                (expense.Notes != null && expense.Notes.Contains(search)));

        var total = await records.LongCountAsync(token);
        var page = records.OrderByDescending(expense => expense.ExpenseDate)
            .ThenByDescending(expense => expense.CreatedAt).ThenByDescending(expense => expense.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize);
        var found = await (from expense in page
                           join category in database.FinancialCategories.AsNoTracking() on expense.CategoryId equals category.Id
                           select new { Expense = expense, Category = new ExpenseCategoryResponse(category.Id, category.Name, category.IsArchived) })
            .OrderByDescending(row => row.Expense.ExpenseDate).ThenByDescending(row => row.Expense.CreatedAt)
            .ThenByDescending(row => row.Expense.Id).ToListAsync(token);

        var responses = new List<ExpenseResponse>(found.Count);
        foreach (var row in found)
        {
            var reference = await funding.DescribeExpenseAsync(row.Expense, token);
            responses.Add(ExpenseResponse.From(row.Expense, row.Category) with
            {
                Funding = reference,
                IncomeSourceId = reference?.Source is { Kind: "income" } source ? source.Id : row.Expense.IncomeSourceId
            });
        }
        return new(responses, query.Page, query.PageSize, total);
    }

    public Task<Expense?> FindAsync(Guid owner, Guid id, CancellationToken token) =>
        Visible(owner).SingleOrDefaultAsync(expense => expense.Id == id, token);

    public Task<Expense?> FindSubmissionAsync(Guid owner, Guid submissionId, CancellationToken token) =>
        database.Expenses.AsNoTracking().SingleOrDefaultAsync(
            expense => expense.UserId == owner && expense.ClientSubmissionId == submissionId, token);

    public Task<ExpenseCategoryResponse?> FindCategoryAsync(Guid owner, Guid id, CancellationToken token) =>
        database.FinancialCategories.AsNoTracking()
            .Where(category => category.Id == id && category.Type == FinancialCategory.Expense &&
                (category.IsSystem || category.UserId == owner))
            .Select(category => new ExpenseCategoryResponse(category.Id, category.Name, category.IsArchived))
            .SingleOrDefaultAsync(token);

    public async Task<string> GetTimezoneAsync(Guid owner, CancellationToken token) =>
        await database.UserPreferences.Where(preferences => preferences.UserId == owner)
            .Select(preferences => preferences.Timezone).SingleOrDefaultAsync(token) ?? RegionalPreferences.DefaultTimezone;

    public void Add(Expense expense) => database.Expenses.Add(expense);

    public Task<bool> IsValidIncomeSourceAsync(Guid owner, Guid incomeId, string currency, DateOnly date,
        CancellationToken token) => database.Incomes.AnyAsync(income =>
            income.Id == incomeId && income.UserId == owner && income.DeletedAt == null &&
            income.Currency == currency && income.IncomeDate <= date, token);

    public async Task SaveAsync(CancellationToken token)
    {
        try
        {
            await database.SaveChangesAsync(token);
        }
        catch (DbUpdateException exception) when (exception.InnerException is MySqlException { Number: 1062 } mysql &&
            mysql.Message.Contains("IX_Expenses_UserId_ClientSubmissionId", StringComparison.Ordinal))
        {
            throw new ExpenseSubmissionConflictException();
        }
    }

    private IQueryable<Expense> Visible(Guid owner) =>
        database.Expenses.Where(expense => expense.UserId == owner && expense.DeletedAt == null);
}
