using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pace.Application.Accounts;
using Pace.Application.Finances;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Api.Controllers;

[ApiController]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
public sealed class FinancialReadController(ICurrentUser current, IIncomeSourceQueries sources,
    IFinancialQueries queries, FinancialReadService finances) : ControllerBase
{
    [HttpGet("/api/incomes/sources")]
    [EndpointSummary("List active income sources and their tracked balances")]
    [ProducesResponseType<FinancialPage<IncomeSourceSummary>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<FinancialPage<IncomeSourceSummary>>> Sources([FromQuery] SourceQuery query, CancellationToken token)
    {
        ValidateCurrency(query.Currency);
        ValidatePage(query.Page, query.PageSize);
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        return current.UserId is { } owner && current.SessionId.HasValue
            ? Ok(await sources.ListAsync(owner, query, token)) : Unauthorized();
    }

    [HttpGet("/api/incomes/{id:guid}/summary")]
    [EndpointSummary("Get a tracked income source balance")]
    [ProducesResponseType<IncomeSourceSummary>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IncomeSourceSummary>> Source(Guid id, CancellationToken token)
    {
        if (current.UserId is not { } owner || !current.SessionId.HasValue)
            return Unauthorized();

        var result = await sources.FindAsync(owner, id, token);
        return result is null ? Problem(statusCode: 404, title: "Income source not found.") : Ok(result);
    }

    [HttpGet("/api/transactions")]
    [EndpointSummary("List combined income and expense history")]
    [EndpointDescription("Sorts by transaction date and creation time descending, then type ascending and ID descending. IncomeSourceId filters to allocated expenses.")]
    [ProducesResponseType<FinancialPage<TransactionResponse>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<FinancialPage<TransactionResponse>>> History([FromQuery] HistoryQuery query, CancellationToken token)
    {
        ValidateCurrency(query.Currency);
        ValidatePage(query.Page, query.PageSize);
        ValidateType(query.Type);
        if (query.From < TransactionRules.EarliestDate || query.To < TransactionRules.EarliestDate || query.From > query.To)
            ModelState.AddModelError("from", "Choose a valid inclusive date range starting in year 1000 or later.");
        if (query.CategoryId == Guid.Empty)
            ModelState.AddModelError("categoryId", "Supply a non-empty category UUID.");
        if (query.IncomeSourceId == Guid.Empty)
            ModelState.AddModelError("incomeSourceId", "Supply a non-empty income UUID.");
        if (Request.Query.ContainsKey("paymentMethod") && !TransactionRules.PaymentMethods.Contains(query.PaymentMethod, StringComparer.Ordinal))
            ModelState.AddModelError("paymentMethod", "Choose a supported payment method.");
        var search = query.Search?.Trim();
        if (search?.Length > 100)
            ModelState.AddModelError("search", "Use no more than 100 characters.");
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        return current.UserId is { } owner && current.SessionId.HasValue
            ? Ok(await queries.HistoryAsync(owner, query with { Search = string.IsNullOrEmpty(search) ? null : search }, token))
            : Unauthorized();
    }

    [HttpGet("/api/finances/summary")]
    [EndpointSummary("Summarize recorded income and expenses in one currency")]
    [ProducesResponseType<FinancialSummary>(StatusCodes.Status200OK)]
    public async Task<ActionResult<FinancialSummary>> Summary([FromQuery] FinanceQuery query, CancellationToken token)
    {
        ValidateCurrency(query.Currency);
        return ModelState.IsValid ? Respond(await finances.SummaryAsync(query, token)) : ValidationProblem(ModelState);
    }

    [HttpGet("/api/finances/categories/summary")]
    [EndpointSummary("Summarize spending or income by category")]
    [ProducesResponseType<CategoryFinancialSummary>(StatusCodes.Status200OK)]
    public async Task<ActionResult<CategoryFinancialSummary>> Categories([FromQuery] CategoryFinanceQuery query, CancellationToken token)
    {
        ValidateCurrency(query.Currency);
        ValidateType(query.Type);
        return ModelState.IsValid ? Respond(await finances.CategoriesAsync(query, token)) : ValidationProblem(ModelState);
    }

    [HttpGet("/api/finances/trends")]
    [EndpointSummary("Get chronological income and expense totals by day or month")]
    [ProducesResponseType<FinancialTrends>(StatusCodes.Status200OK)]
    public async Task<ActionResult<FinancialTrends>> Trends([FromQuery] TrendQuery query, CancellationToken token)
    {
        ValidateCurrency(query.Currency);
        if (Request.Query.ContainsKey("interval") && query.Interval is not ("day" or "month"))
            ModelState.AddModelError("interval", "Choose day or month.");
        return ModelState.IsValid ? Respond(await finances.TrendsAsync(query, token)) : ValidationProblem(ModelState);
    }

    private void ValidateCurrency(string? currency)
    {
        if (Request.Query.ContainsKey("currency") && !RegionalPreferences.IsSupportedCurrency(currency))
            ModelState.AddModelError("currency", "Choose a supported uppercase currency code.");
    }

    private void ValidateType(string? type)
    {
        if (Request.Query.ContainsKey("type") && !FinancialCategory.IsValidType(type))
            ModelState.AddModelError("type", "Choose income or expense.");
    }

    private void ValidatePage(int page, int pageSize)
    {
        if (page < 1 || pageSize is < 1 or > 100 || (page - 1L) * pageSize > int.MaxValue)
            ModelState.AddModelError("page", "Use a positive page number and a page size from 1 to 100.");
    }

    private ActionResult<T> Respond<T>(FinancialRead<T> result) where T : class
    {
        if (result.ValidationError is { } error)
        {
            ModelState.AddModelError("from", error);
            return ValidationProblem(ModelState);
        }
        return result.Value is { } value ? Ok(value) : Unauthorized();
    }
}
