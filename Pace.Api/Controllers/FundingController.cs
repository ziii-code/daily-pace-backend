using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pace.Application.Budgets;
using Pace.Application.Finances;

namespace Pace.Api.Controllers;

[ApiController]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class FundingController(OpeningFundsService funds) : ControllerBase
{
    [HttpGet("/api/opening-funds")]
    [ProducesResponseType<FinancialPage<FundingBalance>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<FinancialPage<FundingBalance>>> List(CancellationToken token, int page = 1, int pageSize = 20)
    {
        if (page < 1 || pageSize is < 1 or > 100 || (page - 1L) * pageSize > int.MaxValue)
            return Problem(statusCode: 400, title: "Use a positive page and a page size from 1 to 100.");
        return Respond(await funds.ListAsync(page, pageSize, token));
    }

    [HttpGet("/api/opening-funds/{id:guid}", Name = nameof(GetOpeningFunds))]
    [ProducesResponseType<FundingBalance>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FundingBalance>> GetOpeningFunds(Guid id, CancellationToken token) =>
        Respond(await funds.GetAsync(new("openingFunds", id), token));

    [HttpGet("/api/funding-sources/{kind}/{id:guid}")]
    [ProducesResponseType<FundingBalance>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FundingBalance>> GetSource(string kind, Guid id, CancellationToken token) =>
        Respond(await funds.GetAsync(new(kind, id), token));

    [HttpPost("/api/opening-funds")]
    [ProducesResponseType<FundingBalance>(StatusCodes.Status200OK)]
    [ProducesResponseType<FundingBalance>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<FundingBalance>> Create(CreateOpeningFunds request, CancellationToken token)
    {
        var result = await funds.CreateAsync(request, token);
        return result.Status == PlanStatus.Created
            ? CreatedAtRoute(nameof(GetOpeningFunds), new { id = result.Value!.Source.Id }, result.Value)
            : Respond(result);
    }

    [HttpPut("/api/opening-funds/{id:guid}")]
    [ProducesResponseType<FundingBalance>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<FundingBalance>> Update(Guid id, UpdateOpeningFunds request, CancellationToken token) =>
        Respond(await funds.UpdateAsync(id, request, token));

    [HttpDelete("/api/opening-funds/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Archive(Guid id, CancellationToken token)
    {
        var result = await funds.ArchiveAsync(id, token);
        return result.Status == PlanStatus.Ok ? NoContent() : Respond(result).Result!;
    }

    private ActionResult<T> Respond<T>(PlanResult<T> result) where T : class => result.Status switch
    {
        PlanStatus.Ok => Ok(result.Value),
        PlanStatus.Missing => Problem(statusCode: 404, title: "Funding source not found."),
        PlanStatus.Conflict => Problem(statusCode: 409, title: "Opening funds conflict with existing funding or submission history."),
        PlanStatus.InvalidSettings => Problem(statusCode: 400, title: "Supply a valid label, amount, currency and local date."),
        _ => Unauthorized()
    };
}
