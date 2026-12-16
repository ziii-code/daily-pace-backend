using System.Text.Json.Serialization;
using Pace.Domain.Entities;
using Pace.Application.Finances;

namespace Pace.Application.Expenses;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateExpenseRequest([property: JsonRequired] Guid ClientSubmissionId,
    [property: JsonRequired] Guid CategoryId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] decimal Amount,
    [property: JsonRequired] string Currency, [property: JsonRequired] DateOnly ExpenseDate,
    [property: JsonRequired] string PaymentMethod, string? Description, string? Notes)
{
    public Guid? IncomeSourceId { get; init; }
    public Guid? OpeningFundsId { get; init; }
    public Guid? BudgetId { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateExpenseRequest([property: JsonRequired] Guid CategoryId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] decimal Amount,
    [property: JsonRequired] DateOnly ExpenseDate, [property: JsonRequired] string PaymentMethod,
    string? Description, string? Notes)
{
    private Guid? incomeSourceId;
    public Guid? IncomeSourceId
    {
        get => incomeSourceId;
        init
        {
            incomeSourceId = value;
            HasIncomeSourceId = true;
        }
    }

    [JsonIgnore]
    public bool HasIncomeSourceId { get; private init; }

    private Guid? openingFundsId;
    public Guid? OpeningFundsId
    {
        get => openingFundsId;
        init { openingFundsId = value; HasOpeningFundsId = true; }
    }

    private Guid? budgetId;
    public Guid? BudgetId
    {
        get => budgetId;
        init { budgetId = value; HasBudgetId = true; }
    }

    [JsonIgnore] public bool HasOpeningFundsId { get; private init; }
    [JsonIgnore] public bool HasBudgetId { get; private init; }
}

public sealed record ExpenseQuery(DateOnly? From, DateOnly? To, Guid? CategoryId, string? Currency,
    string? PaymentMethod, string? Search, int Page = 1, int PageSize = 20);

public sealed record ExpenseCategoryResponse(Guid Id, string Name, bool IsArchived);

public sealed record ExpenseResponse(Guid Id, Guid ClientSubmissionId, decimal Amount, string Currency,
    DateOnly ExpenseDate, string PaymentMethod, string? Description, string? Notes, ExpenseCategoryResponse Category,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, Guid? IncomeSourceId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FundingReference? Funding = null)
{
    public static ExpenseResponse From(Expense expense, ExpenseCategoryResponse category) => new(expense.Id,
        expense.ClientSubmissionId, expense.Amount, expense.Currency, expense.ExpenseDate, expense.PaymentMethod,
        expense.Description, expense.Notes, category, new(DateTime.SpecifyKind(expense.CreatedAt, DateTimeKind.Utc)),
        new(DateTime.SpecifyKind(expense.UpdatedAt, DateTimeKind.Utc)), expense.IncomeSourceId);
}

public sealed record ExpensePage(IReadOnlyList<ExpenseResponse> Items, int Page, int PageSize, long TotalCount);

public enum ExpenseStatus { Success, Created, Unauthorized, Missing, Conflict, InvalidCategory, FutureDate, InvalidIncomeSource, InvalidFunding }

public sealed record ExpenseResult(ExpenseStatus Status, ExpenseResponse? Expense = null);

public interface IExpenseStore
{
    Task<ExpensePage> ListAsync(Guid owner, ExpenseQuery query, CancellationToken token);
    Task<Expense?> FindAsync(Guid owner, Guid id, CancellationToken token);
    Task<Expense?> FindSubmissionAsync(Guid owner, Guid submissionId, CancellationToken token);
    Task<ExpenseCategoryResponse?> FindCategoryAsync(Guid owner, Guid id, CancellationToken token);
    Task<string> GetTimezoneAsync(Guid owner, CancellationToken token);
    Task<bool> IsValidIncomeSourceAsync(Guid owner, Guid incomeId, string currency, DateOnly date, CancellationToken token);
    void Add(Expense expense);
    Task SaveAsync(CancellationToken token);
}

public sealed class ExpenseSubmissionConflictException : Exception;
