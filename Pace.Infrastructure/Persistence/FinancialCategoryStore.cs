using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using Pace.Application.Accounts;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence;

internal sealed class FinancialCategoryStore(PaceDbContext database) : IFinancialCategoryStore
{
    public async Task<IReadOnlyList<FinancialCategory>> ListAsync(Guid owner, string? type, bool includeArchived, CancellationToken token) =>
        await Visible(owner).AsNoTracking()
            .Where(category => (type == null || category.Type == type) && (includeArchived || !category.IsArchived))
            .OrderBy(category => category.Type).ThenBy(category => category.NormalizedName).ThenBy(category => category.Id)
            .ToListAsync(token);

    public Task<FinancialCategory?> FindAsync(Guid owner, Guid id, CancellationToken token) =>
        Visible(owner).SingleOrDefaultAsync(category => category.Id == id, token);

    public Task<bool> NameExistsAsync(Guid owner, string type, string name, Guid? except, CancellationToken token) =>
        Visible(owner).AnyAsync(category => category.Type == type && category.NormalizedName == name &&
            (except == null || category.Id != except), token);

    public void Add(FinancialCategory category) => database.FinancialCategories.Add(category);

    public async Task SaveAsync(CancellationToken token)
    {
        try
        {
            await database.SaveChangesAsync(token);
        }
        catch (DbUpdateException exception) when (exception.InnerException is MySqlException { Number: 1062 } mysql &&
            mysql.Message.Contains("IX_FinancialCategories_Owner_Type_Name", StringComparison.Ordinal))
        {
            throw new CategoryNameConflictException();
        }
    }

    private IQueryable<FinancialCategory> Visible(Guid owner) =>
        database.FinancialCategories.Where(category => category.IsSystem || category.UserId == owner);
}
