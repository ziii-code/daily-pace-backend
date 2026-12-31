using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pace.Api.Authentication;
using Pace.Api.Hosting;
using Pace.Application.Accounts;

namespace Pace.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/auth")]
public sealed class PasswordChangeController(PasswordChangeService passwords, ICurrentUser current,
    ICredentialBudget throttle) : ControllerBase
{
    [HttpPost("change-password")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    [EndpointSummary("Change the authenticated account's password")]
    [EndpointDescription("Requires the current password. A successful change signs out all sessions for this account.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Change(ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        if (current.UserId is not { } userId)
        {
            return Unauthorized();
        }

        var address = RailwayIngress.HasEdgeTransport(HttpContext)
            ? userId.ToString("N")
            : AbuseProtection.AddressKey(HttpContext);
        var retrySeconds = await throttle.AcquireAsync(CredentialAction.PasswordChange, address, userId.ToString("N"), cancellationToken);
        if (retrySeconds > 0)
        {
            AbuseProtection.Rejected(HttpContext, "password-change", retrySeconds);
            return Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many password change attempts.");
        }

        switch (await passwords.ChangeAsync(request, cancellationToken))
        {
            case PasswordChangeResult.Changed:
                return NoContent();
            case PasswordChangeResult.IncorrectPassword:
                ModelState.AddModelError(nameof(request.CurrentPassword), "The current password is incorrect.");
                return ValidationProblem(ModelState);
            default:
                return Unauthorized();
        }
    }
}
