using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pace.Application.Incomes;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Api.Controllers;

[ApiController]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/incomes")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class IncomesController(IncomeService incomes) : ControllerBase
{
    [HttpPost]
    [EndpointSummary("Record a personal income record")]
    [EndpointDescription("Supply a new clientSubmissionId for each income. An identical retry returns 200; different input or a deleted record returns 409.")]
    [ProducesResponseType<IncomeResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<IncomeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<IncomeResponse>> Create(CreateIncomeRequest request, CancellationToken token)
    {
        ValidateSourceName(request.SourceName);
        Validate(request.CategoryId, request.Amount, request.IncomeDate, request.PaymentMethod, request.Description, request.Notes);
        if (request.ClientSubmissionId == Guid.Empty)
            ModelState.AddModelError("clientSubmissionId", "Supply a non-empty submission UUID.");
        if (!RegionalPreferences.IsSupportedCurrency(request.Currency))
            ModelState.AddModelError("currency", "Choose a supported uppercase currency code.");
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        return Respond(await incomes.CreateAsync(request, token));
    }

    [HttpGet]
    [EndpointSummary("List personal income records")]
    [EndpointDescription("Dates are inclusive. Search matches description or notes. Results are ordered by income date, creation time and ID, all descending.")]
    [ProducesResponseType<IncomePage>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IncomePage>> List([FromQuery] IncomeQuery query, CancellationToken token)
    {
        if (query.From < TransactionRules.EarliestDate || query.To < TransactionRules.EarliestDate || query.From > query.To)
            ModelState.AddModelError("from", "Choose a valid date range starting in year 1000 or later.");
        if (query.CategoryId == Guid.Empty)
            ModelState.AddModelError("categoryId", "Supply a non-empty category UUID.");
        if (Request.Query.ContainsKey("currency") && !RegionalPreferences.IsSupportedCurrency(query.Currency))
            ModelState.AddModelError("currency", "Choose a supported uppercase currency code.");
        if (Request.Query.ContainsKey("paymentMethod") && !TransactionRules.PaymentMethods.Contains(query.PaymentMethod, StringComparer.Ordinal))
            ModelState.AddModelError("paymentMethod", "Choose a supported payment method.");
        if (query.Page < 1 || query.PageSize is < 1 or > 100 || (query.Page - 1L) * query.PageSize > int.MaxValue)
            ModelState.AddModelError("page", "Use a positive page number and a page size from 1 to 100.");
        var search = query.Search?.Trim();
        if (search?.Length > 100)
            ModelState.AddModelError("search", "Use no more than 100 characters.");
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        var page = await incomes.ListAsync(query with { Search = string.IsNullOrEmpty(search) ? null : search }, token);
        return page is null ? Unauthorized() : Ok(page);
    }

    [HttpGet("{id:guid}", Name = nameof(GetIncome))]
    [EndpointSummary("Get a personal income record")]
    [ProducesResponseType<IncomeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IncomeResponse>> GetIncome(Guid id, CancellationToken token) =>
        Respond(await incomes.GetAsync(id, token));

    [HttpPut("{id:guid}")]
    [EndpointSummary("Update a personal income record while retaining its currency")]
    [ProducesResponseType<IncomeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<IncomeResponse>> Update(Guid id, UpdateIncomeRequest request, CancellationToken token)
    {
        ValidateSourceName(request.SourceName);
        Validate(request.CategoryId, request.Amount, request.IncomeDate, request.PaymentMethod, request.Description, request.Notes);
        return ModelState.IsValid ? Respond(await incomes.UpdateAsync(id, request, token)) : ValidationProblem(ModelState);
    }

    [HttpDelete("{id:guid}")]
    [EndpointSummary("Soft-delete a personal income record")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken token)
    {
        var result = await incomes.DeleteAsync(id, token);
        return result.Status == IncomeStatus.Success ? NoContent() : Respond(result).Result!;
    }

    private ActionResult<IncomeResponse> Respond(IncomeResult result)
    {
        switch (result.Status)
        {
            case IncomeStatus.InvalidCategory:
                ModelState.AddModelError("categoryId", "Choose an active income category available to your account.");
                return ValidationProblem(ModelState);
            case IncomeStatus.FutureDate:
                ModelState.AddModelError("incomeDate", "Choose today or an earlier date in your time zone.");
                return ValidationProblem(ModelState);
            case IncomeStatus.Created:
                return CreatedAtRoute(nameof(GetIncome), new { result.Income!.Id }, result.Income);
            case IncomeStatus.Success:
                return Ok(result.Income);
            case IncomeStatus.Unauthorized:
                return Unauthorized();
            case IncomeStatus.Missing:
                return Problem(statusCode: 404, title: "Income record not found.");
            case IncomeStatus.Conflict:
                return Problem(statusCode: 409, title: "This submission ID is already in use.");
            case IncomeStatus.ActiveAllocations:
                return Problem(statusCode: 409, title: "This change conflicts with active allocations.",
                    detail: "Remove or reassign the affected expense allocations first.");
            default:
                throw new InvalidOperationException("Unexpected income result.");
        }
    }

    private void ValidateSourceName(string? sourceName)
    {
        if (sourceName?.Trim().Length > 100)
            ModelState.AddModelError("sourceName", "Use no more than 100 characters.");
    }

    private void Validate(Guid categoryId, decimal amount, DateOnly date, string? paymentMethod, string? description, string? notes)
    {
        if (categoryId == Guid.Empty)
            ModelState.AddModelError("categoryId", "Supply a non-empty category UUID.");
        if (!TransactionRules.IsValidAmount(amount))
            ModelState.AddModelError("amount", "Enter a positive amount up to 9999999999999999.99 with at most two decimal places.");
        if (date < TransactionRules.EarliestDate)
            ModelState.AddModelError("incomeDate", "Supply a calendar date in year 1000 or later.");
        if (!TransactionRules.PaymentMethods.Contains(paymentMethod, StringComparer.Ordinal))
            ModelState.AddModelError("paymentMethod", "Choose a supported payment method.");
        if (description?.Trim().Length > TransactionRules.DescriptionMaxLength)
            ModelState.AddModelError("description", "Use no more than 200 characters.");
        if (notes?.Trim().Length > TransactionRules.NotesMaxLength)
            ModelState.AddModelError("notes", "Use no more than 500 characters.");
    }
}
