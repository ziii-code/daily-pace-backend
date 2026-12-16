using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pace.Application.Budgets;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Api.Controllers;

[ApiController]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
public sealed class SpendingPlanController(SpendingPlanService plans) : ControllerBase
{
    [HttpPost("/api/budgets")]
    [EndpointSummary("Create a monthly budget with idempotent submission")]
    [ProducesResponseType<BudgetResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<BudgetResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<ActionResult<BudgetResponse>> Create(CreateBudgetRequest request, CancellationToken token) =>
        CreateCoreAsync(request, fundedRoute: false, token);

    [HttpPost("/api/budgets/funded")]
    [EndpointSummary("Reserve funds from an explicit source and create a monthly budget")]
    [ProducesResponseType<BudgetResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<BudgetResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<ActionResult<BudgetResponse>> CreateFunded(CreateFundedBudgetRequest request, CancellationToken token) =>
        CreateCoreAsync(new(request.ClientSubmissionId, request.Month, request.Currency, request.Amount)
        {
            Name = request.Name,
            FundingSource = request.FundingSource
        }, fundedRoute: true, token);

    private async Task<ActionResult<BudgetResponse>> CreateCoreAsync(CreateBudgetRequest request, bool fundedRoute,
        CancellationToken token)
    {
        if (fundedRoute || request.FundingSource is not null || request.Name is not null)
        {
            if (request.FundingSource is not { Kind: "income" or "openingFunds" } source || source.Id == Guid.Empty)
                ModelState.AddModelError("fundingSource", "Choose an income or opening funds record.");
            if (request.Name?.Trim() is not { Length: > 0 and <= 100 })
                ModelState.AddModelError("name", "Enter a budget name of up to 100 characters.");
        }
        if (!SpendingPlanService.TryMonth(request.Month, out var month) || month.Year == 9999)
            ModelState.AddModelError("month", "Use a calendar month in YYYY-MM format, from year 1000 through 9998.");
        if (request.ClientSubmissionId == Guid.Empty)
            ModelState.AddModelError("clientSubmissionId", "Supply a non-empty submission UUID.");
        if (!RegionalPreferences.IsSupportedCurrency(request.Currency))
            ModelState.AddModelError("currency", "Choose a supported uppercase currency code.");
        ValidateAmount(request.Amount);
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        var result = await plans.CreateAsync(request with { Name = request.Name?.Trim() }, month, token);
        return result.Status == PlanStatus.Created
            ? CreatedAtRoute(nameof(GetBudget), new { result.Value!.Id }, result.Value) : Respond(result);
    }

    [HttpGet("/api/budgets")]
    [EndpointSummary("List the account's historical, current and planned monthly budgets")]
    [ProducesResponseType<BudgetPage>(StatusCodes.Status200OK)]
    public async Task<ActionResult<BudgetPage>> List([FromQuery] BudgetQuery query, CancellationToken token)
    {
        DateOnly? month = null;
        if (Request.Query.ContainsKey("month"))
        {
            if (SpendingPlanService.TryMonth(query.Month, out var parsed))
                month = parsed;
            else
                ModelState.AddModelError("month", "Use a calendar month in YYYY-MM format.");
        }
        ValidateQueryCurrency(query.Currency);
        if (query.Page < 1 || query.PageSize is < 1 or > 100 || (query.Page - 1L) * query.PageSize > int.MaxValue)
            ModelState.AddModelError("page", "Use a positive page number and a page size from 1 to 100.");

        return ModelState.IsValid ? Respond(await plans.ListAsync(query, month, token)) : ValidationProblem(ModelState);
    }

    [HttpGet("/api/budgets/{id:guid}", Name = nameof(GetBudget))]
    [EndpointSummary("Get a monthly budget and recorded spending")]
    [ProducesResponseType<BudgetResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BudgetResponse>> GetBudget(Guid id, CancellationToken token) =>
        Respond(await plans.GetAsync(id, token));

    [HttpPut("/api/budgets/{id:guid}")]
    [EndpointSummary("Change a budget amount from its next applicable local day")]
    [ProducesResponseType<BudgetResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BudgetResponse>> Update(Guid id, UpdateBudgetRequest request, CancellationToken token)
    {
        ValidateAmount(request.Amount);
        return ModelState.IsValid ? Respond(await plans.UpdateAsync(id, request.Amount, token)) : ValidationProblem(ModelState);
    }

    [HttpDelete("/api/budgets/{id:guid}")]
    [EndpointSummary("Archive a monthly budget while retaining its history")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Archive(Guid id, CancellationToken token)
    {
        var result = await plans.ArchiveAsync(id, token);
        return result.Status == PlanStatus.Ok ? NoContent() : Respond(result).Result!;
    }

    [HttpGet("/api/allowances/settings")]
    [EndpointSummary("Get effective and pending allowance settings")]
    [ProducesResponseType<AllowanceSettingsResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<AllowanceSettingsResponse>> Settings(CancellationToken token) =>
        Respond(await plans.SettingsAsync(token));

    [HttpPut("/api/allowances/settings")]
    [EndpointSummary("Configure none, manual or automatic daily allowances")]
    [EndpointDescription("Initial setup can take effect today. Later changes apply on the next local day or the already scheduled future date.")]
    [ProducesResponseType<AllowanceSettingsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AllowanceSettingsResponse>> SetSettings(SetAllowanceRequest request, CancellationToken token) =>
        Respond(await plans.SetAllowanceAsync(request, token));

    [HttpGet("/api/allowances/today")]
    [EndpointSummary("Get today's effective allowance and recorded spending")]
    [ProducesResponseType<AllowanceDay>(StatusCodes.Status200OK)]
    public async Task<ActionResult<AllowanceDay>> Today(CancellationToken token) =>
        Respond(await plans.TodayAsync(token));

    [HttpGet("/api/allowances/history")]
    [EndpointSummary("Get up to 93 local dates of allowance targets and spending")]
    [EndpointDescription("Dates are inclusive and must end no later than today. Currency is optional, and limits are shown only where the configuration uses that currency.")]
    [ProducesResponseType<AllowanceHistory>(StatusCodes.Status200OK)]
    public async Task<ActionResult<AllowanceHistory>> History([FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] string? currency, CancellationToken token)
    {
        ValidateQueryCurrency(currency);
        return ModelState.IsValid ? Respond(await plans.HistoryAsync(from, to, currency, token), "from") : ValidationProblem(ModelState);
    }

    private ActionResult<T> Respond<T>(PlanResult<T> result, string dateField = "month") where T : class
    {
        switch (result.Status)
        {
            case PlanStatus.Ok:
                return Ok(result.Value);
            case PlanStatus.Unauthorized:
                return Unauthorized();
            case PlanStatus.Missing:
                return Problem(statusCode: 404, title: "Budget not found.");
            case PlanStatus.Conflict:
                return Problem(statusCode: 409, title: "Budget operation conflicts with an existing budget or historical record.");
            case PlanStatus.Unavailable:
                return Problem(statusCode: 409, title: "Automatic allowances require a monthly budget for the effective date and currency.");
            case PlanStatus.FundingUnavailable:
                return Problem(statusCode: 409, title: "The funding source is ineligible or has insufficient unallocated funds.");
            case PlanStatus.InvalidMonth:
                ModelState.AddModelError(dateField, dateField == "from" ?
                    "Use up to 93 inclusive local calendar dates ending no later than today." :
                    "Choose a month with an applicable current or future effective date.");
                return ValidationProblem(ModelState);
            case PlanStatus.InvalidSettings:
                ModelState.AddModelError("mode", "Use none with no currency, amount or rollover; manual with a supported currency and a positive amount; or automatic with a supported currency and no amount.");
                return ValidationProblem(ModelState);
            default:
                throw new InvalidOperationException("Unexpected spending plan result.");
        }
    }

    private void ValidateQueryCurrency(string? currency)
    {
        if (Request.Query.ContainsKey("currency") && !RegionalPreferences.IsSupportedCurrency(currency))
            ModelState.AddModelError("currency", "Choose a supported uppercase currency code.");
    }

    private void ValidateAmount(decimal amount)
    {
        if (!TransactionRules.IsValidAmount(amount))
            ModelState.AddModelError("amount", "Enter a positive amount up to 9999999999999999.99 with at most two decimal places.");
    }
}
