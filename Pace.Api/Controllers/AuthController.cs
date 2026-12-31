using System.ComponentModel.DataAnnotations;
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
[Route("api/auth")]
public sealed class AuthController(
    IEmailIntake intake, EmailVerificationService verification) : ControllerBase
{
    [HttpPost("register")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    [AllowAnonymous]
    [EnableRateLimiting("email-verification")]
    [EmailBudget]
    [EndpointSummary("Register a Daily Pace account")]
    [EndpointDescription("Creates an active account with an unverified email address. Passwords must be 8 to 128 characters and confirmation must match exactly.")]
    [ProducesResponseType<RegistrationResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<RegistrationResponse>> Register(
        RegistrationRequest request, CancellationToken cancellationToken)
    {
        var result = await intake.RegisterAsync(request, cancellationToken);
        if (result.Errors is not null)
        {
            foreach (var (field, messages) in result.Errors)
            {
                foreach (var message in messages)
                {
                    ModelState.AddModelError(field, message);
                }
            }

            return ValidationProblem(ModelState);
        }

        if (result.EmailConflict)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "An account already exists for this email address.");
        }

        return StatusCode(StatusCodes.Status201Created, result.Account);
    }

    [HttpPost("verify-email")]
    [CredentialFailureDelay]
    [AllowAnonymous]
    [EnableRateLimiting("email-verification")]
    [EmailBudget]
    [EndpointSummary("Verify an account email using a six-digit code")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> VerifyEmail(VerifyEmailRequest request, CancellationToken cancellationToken)
    {
        var email = request.Email.Trim();
        if (AccountUser.IsValidEmail(email) && await verification.VerifyAsync(email, request.Code, cancellationToken))
        {
            return NoContent();
        }

        ModelState.AddModelError(nameof(request.Code), "The verification code is invalid or unavailable.");
        return ValidationProblem(ModelState);
    }

    [HttpPost("resend-verification")]
    [AllowAnonymous]
    [EnableRateLimiting("email-verification")]
    [EmailBudget]
    [EndpointSummary("Request another email verification code")]
    [EndpointDescription("An accepted response does not confirm account existence or email delivery.")]
    [ProducesResponseType<ResendVerificationResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<ResendVerificationResponse>> ResendVerification(ResendVerificationRequest request)
    {
        var email = request.Email.Trim();
        if (!AccountUser.IsValidEmail(email))
        {
            ModelState.AddModelError(nameof(request.Email), "Enter a valid email address.");
            return ValidationProblem(ModelState);
        }

        if (!await intake.EnqueueAsync(EmailPurpose.Verification, email, HttpContext.RequestAborted))
        {
            AbuseProtection.Rejected(HttpContext, "verification-queue");
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Verification requests are temporarily unavailable.");
        }

        return Accepted(new ResendVerificationResponse("If the account is eligible, a verification email may be sent."));
    }
}

public sealed class VerifyEmailRequest
{
    [Required, StringLength(AccountUser.EmailMaxLength)]
    public string Email { get; init; } = "";

    [Required, RegularExpression("[0-9]{6}")]
    public string Code { get; init; } = "";
}

public sealed class ResendVerificationRequest
{
    [Required, StringLength(AccountUser.EmailMaxLength)]
    public string Email { get; init; } = "";
}

public sealed record ResendVerificationResponse(string Message);
