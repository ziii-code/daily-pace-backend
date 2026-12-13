using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using Pace.Application.Dashboard;

namespace Pace.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/dashboard")]
public sealed class DashboardController(DashboardService dashboard) : ControllerBase
{
    [HttpGet("summary")]
    [EndpointSummary("Get a dashboard spending snapshot for the signed-in account")]
    [EndpointDescription("Returns today and the previous six local dates in the saved currency, plus up to four recent expenses in their original currencies. Budget and pace metrics are unavailable. Successful responses use Cache-Control: private, no-store.")]
    [ProducesResponseType<DashboardSummaryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<DashboardSummaryResponse>> Summary([FromQuery] Guid? incomeSourceId,
        CancellationToken cancellationToken)
    {
        if (incomeSourceId == Guid.Empty)
        {
            ModelState.AddModelError("incomeSourceId", "Supply a non-empty income UUID.");
            return ValidationProblem(ModelState);
        }
        var summary = await dashboard.GetSummaryAsync(cancellationToken, incomeSourceId);
        if (summary is null)
            return Unauthorized();
        if (incomeSourceId.HasValue && summary.SelectedIncomeSource is null)
            return Problem(statusCode: 404, title: "Income source not found.");

        Response.Headers[HeaderNames.CacheControl] = "private, no-store";
        return Ok(summary);
    }
}
