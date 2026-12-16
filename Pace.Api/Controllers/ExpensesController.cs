using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pace.Application.Expenses;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Api.Controllers;

[ApiController]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/expenses")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class ExpensesController(ExpenseService expenses) : ControllerBase
{
    [HttpPost]
    [EndpointSummary("Record a personal expense")]
    [EndpointDescription("Supply a new clientSubmissionId for each expense. An identical retry returns 200; different input or a deleted expense returns 409.")]
    [ProducesResponseType<ExpenseResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ExpenseResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ExpenseResponse>> Create(CreateExpenseRequest request, CancellationToken token)
    {
        Validate(request.CategoryId, request.Amount, request.ExpenseDate, request.PaymentMethod, request.Description, request.Notes);
        if (request.ClientSubmissionId == Guid.Empty)
            ModelState.AddModelError("clientSubmissionId", "Supply a non-empty submission UUID.");
        if (!RegionalPreferences.IsSupportedCurrency(request.Currency))
            ModelState.AddModelError("currency", "Choose a supported uppercase currency code.");
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        return Respond(await expenses.CreateAsync(request, token));
    }

    [HttpGet]
    [EndpointSummary("List personal expenses")]
    [EndpointDescription("Dates are inclusive. Search matches description or notes. Results are ordered by expense date, creation time and ID, all descending.")]
    [ProducesResponseType<ExpensePage>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ExpensePage>> List([FromQuery] ExpenseQuery query, CancellationToken token)
    {
        if (query.From < Expense.EarliestDate || query.To < Expense.EarliestDate || query.From > query.To)
            ModelState.AddModelError("from", "Choose a valid date range starting in year 1000 or later.");
        if (query.CategoryId == Guid.Empty)
            ModelState.AddModelError("categoryId", "Supply a non-empty category UUID.");
        if (Request.Query.ContainsKey("currency") && !RegionalPreferences.IsSupportedCurrency(query.Currency))
            ModelState.AddModelError("currency", "Choose a supported uppercase currency code.");
        if (Request.Query.ContainsKey("paymentMethod") && !Expense.PaymentMethods.Contains(query.PaymentMethod, StringComparer.Ordinal))
            ModelState.AddModelError("paymentMethod", "Choose a supported payment method.");
        if (query.Page < 1 || query.PageSize is < 1 or > 100 || (query.Page - 1L) * query.PageSize > int.MaxValue)
            ModelState.AddModelError("page", "Use a positive page number and a page size from 1 to 100.");
        var search = query.Search?.Trim();
        if (search?.Length > 100)
            ModelState.AddModelError("search", "Use no more than 100 characters.");
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        var page = await expenses.ListAsync(query with { Search = string.IsNullOrEmpty(search) ? null : search }, token);
        return page is null ? Unauthorized() : Ok(page);
    }

    [HttpGet("{id:guid}", Name = nameof(GetExpense))]
    [EndpointSummary("Get a personal expense")]
    [ProducesResponseType<ExpenseResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ExpenseResponse>> GetExpense(Guid id, CancellationToken token) =>
        Respond(await expenses.GetAsync(id, token));

    [HttpPut("{id:guid}")]
    [EndpointSummary("Update a personal expense while retaining its currency")]
    [ProducesResponseType<ExpenseResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ExpenseResponse>> Update(Guid id, UpdateExpenseRequest request, CancellationToken token)
    {
        Validate(request.CategoryId, request.Amount, request.ExpenseDate, request.PaymentMethod, request.Description, request.Notes);
        return ModelState.IsValid ? Respond(await expenses.UpdateAsync(id, request, token)) : ValidationProblem(ModelState);
    }

    [HttpDelete("{id:guid}")]
    [EndpointSummary("Soft-delete a personal expense")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken token)
    {
        var result = await expenses.DeleteAsync(id, token);
        return result.Status == ExpenseStatus.Success ? NoContent() : Respond(result).Result!;
    }

    private ActionResult<ExpenseResponse> Respond(ExpenseResult result)
    {
        switch (result.Status)
        {
            case ExpenseStatus.InvalidCategory:
                ModelState.AddModelError("categoryId", "Choose an active expense category available to your account.");
                return ValidationProblem(ModelState);
            case ExpenseStatus.FutureDate:
                ModelState.AddModelError("expenseDate", "Choose today or an earlier date in your time zone.");
                return ValidationProblem(ModelState);
            case ExpenseStatus.InvalidIncomeSource:
                ModelState.AddModelError("incomeSourceId", "Choose an active income source in the expense currency dated on or before the expense.");
                return ValidationProblem(ModelState);
            case ExpenseStatus.InvalidFunding:
                ModelState.AddModelError("funding", "Choose one eligible budget or direct source in the expense currency and date.");
                return ValidationProblem(ModelState);
            case ExpenseStatus.Created:
                return CreatedAtRoute(nameof(GetExpense), new { result.Expense!.Id }, result.Expense);
            case ExpenseStatus.Success:
                return Ok(result.Expense);
            case ExpenseStatus.Unauthorized:
                return Unauthorized();
            case ExpenseStatus.Missing:
                return Problem(statusCode: 404, title: "Expense not found.");
            case ExpenseStatus.Conflict:
                return Problem(statusCode: 409, title: "This submission ID is already in use.");
            default:
                throw new InvalidOperationException("Unexpected expense result.");
        }
    }

    private void Validate(Guid categoryId, decimal amount, DateOnly date, string? paymentMethod, string? description, string? notes)
    {
        if (categoryId == Guid.Empty)
            ModelState.AddModelError("categoryId", "Supply a non-empty category UUID.");
        if (!Expense.IsValidAmount(amount))
            ModelState.AddModelError("amount", "Enter a positive amount up to 9999999999999999.99 with at most two decimal places.");
        if (date < Expense.EarliestDate)
            ModelState.AddModelError("expenseDate", "Supply a calendar date in year 1000 or later.");
        if (!Expense.PaymentMethods.Contains(paymentMethod, StringComparer.Ordinal))
            ModelState.AddModelError("paymentMethod", "Choose a supported payment method.");
        if (description?.Trim().Length > Expense.DescriptionMaxLength)
            ModelState.AddModelError("description", "Use no more than 200 characters.");
        if (notes?.Trim().Length > Expense.NotesMaxLength)
            ModelState.AddModelError("notes", "Use no more than 500 characters.");
    }
}
