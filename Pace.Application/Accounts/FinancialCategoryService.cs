using System.Text.Json.Serialization;
using Pace.Domain.Entities;

namespace Pace.Application.Accounts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateCategoryRequest(string Name, string Type, string Icon, string Color);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateCategoryRequest(string Name, string Icon, string Color);

public sealed record CategoryResponse(Guid Id, string Name, string Type, string Icon, string Color,
    bool IsSystem, bool IsArchived, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static CategoryResponse From(FinancialCategory category) => new(category.Id, category.Name,
        category.Type, category.Icon, category.Color, category.IsSystem, category.IsArchived,
        new(DateTime.SpecifyKind(category.CreatedAt, DateTimeKind.Utc)),
        new(DateTime.SpecifyKind(category.UpdatedAt, DateTimeKind.Utc)));
}

public interface IFinancialCategoryStore
{
    Task<IReadOnlyList<FinancialCategory>> ListAsync(Guid owner, string? type, bool includeArchived, CancellationToken cancellationToken);
    Task<FinancialCategory?> FindAsync(Guid owner, Guid id, CancellationToken cancellationToken);
    Task<bool> NameExistsAsync(Guid owner, string type, string name, Guid? except, CancellationToken cancellationToken);
    void Add(FinancialCategory category);
    Task SaveAsync(CancellationToken cancellationToken);
}

public sealed class CategoryNameConflictException : Exception;
public enum CategoryStatus { Success, Unauthorized, Missing, Forbidden, Duplicate }
public sealed record CategoryResult(CategoryStatus Status, CategoryResponse? Category = null);

public sealed class FinancialCategoryService(ICurrentUser current, ISessionStore sessions,
    IFinancialCategoryStore categories, TimeProvider clock)
{
    public async Task<IReadOnlyList<CategoryResponse>?> ListAsync(string? type, bool includeArchived, CancellationToken token)
    {
        if (current.UserId is not { } owner || current.SessionId is null)
            return null;

        var records = await categories.ListAsync(owner, type, includeArchived, token);
        return records.Select(CategoryResponse.From).ToArray();
    }

    public async Task<CategoryResult> GetAsync(Guid id, CancellationToken token)
    {
        if (current.UserId is not { } owner || current.SessionId is null)
            return new(CategoryStatus.Unauthorized);

        var category = await categories.FindAsync(owner, id, token);
        return category is null ? new(CategoryStatus.Missing) : Success(category);
    }

    public Task<CategoryResult> CreateAsync(CreateCategoryRequest request, CancellationToken token) =>
        WriteAsync(async (owner, now) =>
        {
            if (await categories.NameExistsAsync(owner, request.Type, FinancialCategory.NormalizeName(request.Name), null, token))
                return new(CategoryStatus.Duplicate);

            var category = new FinancialCategory(owner, request.Name, request.Type, request.Icon, request.Color, now);
            categories.Add(category);
            await categories.SaveAsync(token);
            return Success(category);
        }, token);

    public Task<CategoryResult> UpdateAsync(Guid id, UpdateCategoryRequest request, CancellationToken token) =>
        ChangeAsync(id, async (owner, category, now) =>
        {
            if (await categories.NameExistsAsync(owner, category.Type, FinancialCategory.NormalizeName(request.Name), id, token))
                return new(CategoryStatus.Duplicate);

            category.Update(request.Name, request.Icon, request.Color, now);
            await categories.SaveAsync(token);
            return Success(category);
        }, token);

    public Task<CategoryResult> SetArchivedAsync(Guid id, bool archived, CancellationToken token) =>
        ChangeAsync(id, (_, category, now) =>
        {
            category.SetArchived(archived, now);
            return Task.FromResult(Success(category));
        }, token);

    private Task<CategoryResult> ChangeAsync(Guid id, Func<Guid, FinancialCategory, DateTime, Task<CategoryResult>> change,
        CancellationToken token) => WriteAsync(async (owner, now) =>
    {
        var category = await categories.FindAsync(owner, id, token);
        if (category is null)
            return new(CategoryStatus.Missing);

        return category.IsSystem ? new(CategoryStatus.Forbidden) : await change(owner, category, now);
    }, token);

    private async Task<CategoryResult> WriteAsync(Func<Guid, DateTime, Task<CategoryResult>> write, CancellationToken token)
    {
        if (current.UserId is not { } owner || current.SessionId is not { } session)
            return new(CategoryStatus.Unauthorized);

        try
        {
            return await sessions.WithAccountLockAsync<CategoryResult>(owner, async _ =>
            {
                var now = clock.GetUtcNow().UtcDateTime;
                return await sessions.FindEligibleProfileAsync(owner, session, now, token) is null
                    ? new(CategoryStatus.Unauthorized) : await write(owner, now);
            }, token) ?? new(CategoryStatus.Unauthorized);
        }
        catch (CategoryNameConflictException)
        {
            return new(CategoryStatus.Duplicate);
        }
    }

    private static CategoryResult Success(FinancialCategory category) => new(CategoryStatus.Success, CategoryResponse.From(category));
}
