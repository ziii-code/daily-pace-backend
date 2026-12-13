using System.Text.Json.Serialization;
using Pace.Domain.Entities;

namespace Pace.Application.Incomes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateIncomeRequest([property: JsonRequired] Guid ClientSubmissionId,
    [property: JsonRequired] Guid CategoryId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] decimal Amount,
    [property: JsonRequired] string Currency, [property: JsonRequired] DateOnly IncomeDate,
    [property: JsonRequired] string PaymentMethod, string? Description, string? Notes)
{
    public string? SourceName { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateIncomeRequest([property: JsonRequired] Guid CategoryId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] decimal Amount,
    [property: JsonRequired] DateOnly IncomeDate, [property: JsonRequired] string PaymentMethod,
    string? Description, string? Notes)
{
    private string? sourceName;
    public string? SourceName
    {
        get => sourceName;
        init { sourceName = value; HasSourceName = true; }
    }

    [JsonIgnore]
    public bool HasSourceName { get; private init; }
}

public sealed record IncomeQuery(DateOnly? From, DateOnly? To, Guid? CategoryId, string? Currency,
    string? PaymentMethod, string? Search, int Page = 1, int PageSize = 20);

public sealed record IncomeCategoryResponse(Guid Id, string Name, bool IsArchived);

public sealed record IncomeResponse(Guid Id, Guid ClientSubmissionId, decimal Amount, string Currency,
    DateOnly IncomeDate, string PaymentMethod, string? Description, string? Notes, IncomeCategoryResponse Category,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string? SourceName = null, string? Label = null)
{
    public static IncomeResponse From(Income income, IncomeCategoryResponse category) => new(income.Id,
        income.ClientSubmissionId, income.Amount, income.Currency, income.IncomeDate, income.PaymentMethod,
        income.Description, income.Notes, category, new(DateTime.SpecifyKind(income.CreatedAt, DateTimeKind.Utc)),
        new(DateTime.SpecifyKind(income.UpdatedAt, DateTimeKind.Utc)), income.SourceName,
        IncomeSourceLabel.Format(category.Name, income.SourceName, income.Description));
}

public static class IncomeSourceLabel
{
    public static string Format(string category, string? sourceName, string? description) =>
        sourceName is not null ? $"{category} from {sourceName}" : description ?? category;
}

public sealed record IncomePage(IReadOnlyList<IncomeResponse> Items, int Page, int PageSize, long TotalCount);

public enum IncomeStatus { Success, Created, Unauthorized, Missing, Conflict, InvalidCategory, FutureDate, ActiveAllocations }

public sealed record IncomeResult(IncomeStatus Status, IncomeResponse? Income = null);

public interface IIncomeStore
{
    Task<IncomePage> ListAsync(Guid owner, IncomeQuery query, CancellationToken token);
    Task<Income?> FindAsync(Guid owner, Guid id, CancellationToken token);
    Task<Income?> FindSubmissionAsync(Guid owner, Guid submissionId, CancellationToken token);
    Task<IncomeCategoryResponse?> FindCategoryAsync(Guid owner, Guid id, CancellationToken token);
    Task<string> GetTimezoneAsync(Guid owner, CancellationToken token);
    Task<bool> HasActiveAllocationsAsync(Guid owner, Guid incomeId, DateOnly? before, CancellationToken token);
    void Add(Income income);
    Task SaveAsync(CancellationToken token);
}

public sealed class IncomeSubmissionConflictException : Exception;
