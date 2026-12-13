using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pace.Application.Accounts;
using Pace.Application.Dashboard;

namespace Pace.Api.Controllers;

[ApiController]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class FinancialActivityController(ICurrentUser current, IFinancialActivityStore activity) : ControllerBase
{
    [HttpPost("/api/dashboard/no-spend-days/today")]
    [EndpointSummary("Confirm no spending for today's local date")]
    [ProducesResponseType<NoSpendConfirmation>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<NoSpendConfirmation>> Confirm(CancellationToken token)
    {
        if (current.UserId is not { } user || current.SessionId is not { } session)
            return Unauthorized();
        var result = await activity.ConfirmAsync(user, session, token);
        return result.Status switch
        {
            FinancialActivityStatus.Ok => Ok(result.Data),
            FinancialActivityStatus.ExpenseExists => Problem(statusCode: 409, title: "Today has recorded expenses."),
            _ => Unauthorized()
        };
    }

    [HttpGet("/api/notifications")]
    [EndpointSummary("List existing financial notifications newest first")]
    [ProducesResponseType<FinancialNotificationPage>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<FinancialNotificationPage>> List(CancellationToken token,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] bool unreadOnly = false)
    {
        if (page < 1 || pageSize is < 1 or > 100 || (page - 1L) * pageSize > int.MaxValue)
        {
            ModelState.AddModelError("page", "Use a positive page and a page size from 1 to 100.");
            return ValidationProblem(ModelState);
        }
        if (current.UserId is not { } user || current.SessionId is not { } session)
            return Unauthorized();
        var result = await activity.ListAsync(user, session, page, pageSize, unreadOnly, token);
        return result.Status == FinancialActivityStatus.Ok ? Ok(result.Data) : Unauthorized();
    }

    [HttpPost("/api/notifications/sync")]
    [EndpointSummary("Check current financial events and save eligible in-app notifications")]
    [ProducesResponseType<NotificationSync>(StatusCodes.Status200OK)]
    public async Task<ActionResult<NotificationSync>> Sync(CancellationToken token)
    {
        if (current.UserId is not { } user || current.SessionId is not { } session)
            return Unauthorized();
        var result = await activity.SyncAsync(user, session, token);
        return result.Status == FinancialActivityStatus.Ok ? Ok(result.Data) : Unauthorized();
    }

    [HttpPut("/api/notifications/{id:guid}/read")]
    [EndpointSummary("Mark an owned financial notification as read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken token)
    {
        if (current.UserId is not { } user || current.SessionId is not { } session)
            return Unauthorized();
        var result = await activity.MarkReadAsync(user, session, id, token);
        return result.Status switch
        {
            FinancialActivityStatus.Ok => NoContent(),
            FinancialActivityStatus.Missing => Problem(statusCode: 404, title: "Notification not found."),
            _ => Unauthorized()
        };
    }
}
