using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pace.Application.Accounts;
using Pace.Api.Hosting;
using Pace.Api.Authentication;
using AccountUser = Pace.Domain.Entities.User;

namespace Pace.Api.Controllers;

[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[AllowAnonymous]
[EnableRateLimiting("password-reset")]
[Route("api/auth")]
public sealed class PasswordResetController(IEmailIntake requests, PasswordResetService resets) : ControllerBase
{
    [HttpPost("forgot-password")]
    [EmailBudget]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    [EndpointSummary("Request a password reset code")]
    [ProducesResponseType<ForgotPasswordResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<ForgotPasswordResponse>> Forgot(ForgotPasswordRequest request)
    {
        if (!AccountUser.IsValidEmail(request.Email.Trim()))
        {
            ModelState.AddModelError(nameof(request.Email), "Enter a valid email address.");
            return ValidationProblem(ModelState);
        }

        if (!await requests.EnqueueAsync(EmailPurpose.Recovery, request.Email, HttpContext.RequestAborted))
        {
            AbuseProtection.Rejected(HttpContext, "reset-queue");
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Password reset requests are temporarily unavailable.");
        }
        return Accepted(new ForgotPasswordResponse("If the account is eligible, a password reset email may be sent."));
    }

    [HttpPost("verify-reset-code")]
    [CredentialFailureDelay]
    [EmailBudget]
    [EndpointSummary("Exchange a valid reset code for a one-time reset token")]
    [ProducesResponseType<ResetGrantResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<ResetGrantResponse>> Verify(VerifyResetCodeRequest request, CancellationToken cancellationToken)
    {
        var result = AccountUser.IsValidEmail(request.Email.Trim())
            ? await resets.VerifyAsync(request.Email, request.Code, cancellationToken)
            : null;
        if (result is null)
        {
            ModelState.AddModelError(nameof(request.Code), "The password reset code is invalid or unavailable.");
            return ValidationProblem(ModelState);
        }
        return Ok(result);
    }

    [HttpPost("reset-password")]
    [CredentialFailureDelay]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    [EndpointSummary("Change the password and revoke all existing sessions")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Reset(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        if (!await resets.ResetAsync(request.ResetToken, request.NewPassword, cancellationToken))
        {
            ModelState.AddModelError(nameof(request.ResetToken), "The password reset token is invalid or unavailable.");
            return ValidationProblem(ModelState);
        }
        return NoContent();
    }
}
