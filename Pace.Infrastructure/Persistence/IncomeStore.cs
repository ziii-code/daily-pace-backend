using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using Pace.Application.Incomes;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Infrastructure.Persistence;

internal sealed class IncomeStore(PaceDbContext database) : IIncomeStore
{
    public async Task<IncomePage> ListAsync(Guid owner, IncomeQuery query, CancellationToken token)
    {
        var records = Visible(owner).AsNoTracking();
        if (query.From is { } from)
            records = records.Where(income => income.IncomeDate >= from);
        if (query.To is { } to)
            records = records.Where(income => income.IncomeDate <= to);
        if (query.CategoryId is { } categoryId)
            records = records.Where(income => income.CategoryId == categoryId);
        if (query.Currency is { } currency)
            records = records.Where(income => income.Currency == currency);
        if (query.PaymentMethod is { } paymentMethod)
            records = records.Where(income => income.PaymentMethod == paymentMethod);
        if (query.Search is { } search)
            records = records.Where(income => (income.Description != null && income.Description.Contains(search)) ||
                (income.Notes != null && income.Notes.Contains(search)));

        var total = await records.LongCountAsync(token);
        var page = records.OrderByDescending(income => income.IncomeDate)
            .ThenByDescending(income => income.CreatedAt).ThenByDescending(income => income.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize);
        var found = await (from income in page
                           join category in database.FinancialCategories.AsNoTracking() on income.CategoryId equals category.Id
                           select new { Income = income, Category = new IncomeCategoryResponse(category.Id, category.Name, category.IsArchived) })
            .OrderByDescending(row => row.Income.IncomeDate).ThenByDescending(row => row.Income.CreatedAt)
            .ThenByDescending(row => row.Income.Id).ToListAsync(token);

        return new(found.Select(row => IncomeResponse.From(row.Income, row.Category)).ToArray(),
            query.Page, query.PageSize, total);
    }

    public Task<Income?> FindAsync(Guid owner, Guid id, CancellationToken token) =>
        Visible(owner).SingleOrDefaultAsync(income => income.Id == id, token);

    public Task<Income?> FindSubmissionAsync(Guid owner, Guid submissionId, CancellationToken token) =>
        database.Incomes.AsNoTracking().SingleOrDefaultAsync(
            income => income.UserId == owner && income.ClientSubmissionId == submissionId, token);

    public Task<IncomeCategoryResponse?> FindCategoryAsync(Guid owner, Guid id, CancellationToken token) =>
        database.FinancialCategories.AsNoTracking()
            .Where(category => category.Id == id && category.Type == FinancialCategory.Income &&
                (category.IsSystem || category.UserId == owner))
            .Select(category => new IncomeCategoryResponse(category.Id, category.Name, category.IsArchived))
            .SingleOrDefaultAsync(token);

    public async Task<string> GetTimezoneAsync(Guid owner, CancellationToken token) =>
        await database.UserPreferences.Where(preferences => preferences.UserId == owner)
            .Select(preferences => preferences.Timezone).SingleOrDefaultAsync(token) ?? RegionalPreferences.DefaultTimezone;

    public void Add(Income income) => database.Incomes.Add(income);

    public Task<bool> HasActiveAllocationsAsync(Guid owner, Guid incomeId, DateOnly? before,
        CancellationToken token) => database.Expenses.AnyAsync(expense => expense.UserId == owner &&
            expense.IncomeSourceId == incomeId && expense.DeletedAt == null &&
            (before == null || expense.ExpenseDate < before), token);

    public async Task SaveAsync(CancellationToken token)
    {
        try
        {
            await database.SaveChangesAsync(token);
        }
        catch (DbUpdateException exception) when (exception.InnerException is MySqlException { Number: 1062 } mysql &&
            mysql.Message.Contains("IX_Incomes_UserId_ClientSubmissionId", StringComparison.Ordinal))
        {
            throw new IncomeSubmissionConflictException();
        }
    }

    private IQueryable<Income> Visible(Guid owner) =>
        database.Incomes.Where(income => income.UserId == owner && income.DeletedAt == null);
}
