using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pace.Application.Finances;
using Pace.Application.Savings;

namespace Pace.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/savings")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
public sealed class SavingsController(SavingsService savings) : ControllerBase
{
    [HttpPost("plans")]
    [ProducesResponseType<SavingsPlanResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<SavingsPlanResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<SavingsPlanResponse>> CreatePlan(CreateSavingsPlanRequest request, CancellationToken token)
    {
        var result = await savings.CreatePlanAsync(request, token);
        return result.Status == SavingsStatus.Created
            ? CreatedAtRoute(nameof(GetSavingsPlan), new { id = result.Data!.Id }, result.Data) : Respond(result);
    }

    [HttpGet("plans")]
    [ProducesResponseType<FinancialPage<SavingsPlanResponse>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<FinancialPage<SavingsPlanResponse>>> ListPlans([FromQuery] SavingsPlanQuery query,
        CancellationToken token) => Respond(await savings.ListAsync(query, token));

    [HttpGet("plans/{id:guid}", Name = nameof(GetSavingsPlan))]
    [ProducesResponseType<SavingsPlanResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SavingsPlanResponse>> GetSavingsPlan(Guid id, CancellationToken token) =>
        Respond(await savings.DetailAsync(id, token));

    [HttpPost("plans/{id:guid}/contributions")]
    [ProducesResponseType<SavingsContributionResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<SavingsContributionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<SavingsContributionResponse>> RecordContribution(Guid id,
        CreateSavingsContributionRequest request, CancellationToken token)
    {
        var result = await savings.RecordAsync(id, request, token);
        return result.Status == SavingsStatus.Created
            ? CreatedAtRoute(nameof(GetSavingsPlan), new { id }, result.Data) : Respond(result);
    }

    [HttpGet("plans/{id:guid}/contributions")]
    [ProducesResponseType<FinancialPage<SavingsContributionResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FinancialPage<SavingsContributionResponse>>> History(Guid id,
        [FromQuery] SavingsHistoryQuery query, CancellationToken token) => Respond(await savings.HistoryAsync(id, query, token));

    [HttpGet("plans/{id:guid}/calendar")]
    [ProducesResponseType<SavingsCalendarResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SavingsCalendarResponse>> Calendar(Guid id, [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to, CancellationToken token) => Respond(await savings.CalendarAsync(id, from, to, token));

    [HttpGet("summary")]
    [ProducesResponseType<SavingsOverview>(StatusCodes.Status200OK)]
    public async Task<ActionResult<SavingsOverview>> Summary([FromQuery] string? currency, CancellationToken token) =>
        Respond(await savings.SummaryAsync(currency, token));

    [HttpPut("plans/{id:guid}/reminder-time")]
    [ProducesResponseType<SavingsReminder>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SavingsReminder>> ReminderTime(Guid id, UpdateSavingsReminderRequest request,
        CancellationToken token) => Respond(await savings.ConfigureReminderAsync(id, request, token));

    private ActionResult<T> Respond<T>(SavingsResult<T> result) where T : class => result.Status switch
    {
        SavingsStatus.Ok => Ok(result.Data),
        SavingsStatus.Missing => Problem(statusCode: 404, title: result.Error),
        SavingsStatus.Invalid => Problem(statusCode: 400, title: result.Error),
        SavingsStatus.Conflict => Problem(statusCode: 409, title: result.Error),
        _ => Unauthorized()
    };
}
