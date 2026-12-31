using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pace.Api.Authentication;
using Pace.Api.Hosting;
using Pace.Application.Accounts;
using AccountUser = Pace.Domain.Entities.User;

namespace Pace.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AccountSessionController(
    LoginService login, ICredentialBudget throttle, ICurrentUser currentUser, SessionService sessions) : ControllerBase
{
    [HttpPost("login")]
    [CredentialFailureDelay]
    [AllowAnonymous]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [EndpointSummary("Sign in and start an independent session")]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<TokenResponse>> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        if (!AccountUser.IsValidEmail(request.Email.Trim()))
        {
            ModelState.AddModelError(nameof(request.Email), "Enter a valid email address.");
            return ValidationProblem(ModelState);
        }

        var normalizedEmail = AccountUser.NormalizeEmail(request.Email);
        var address = AbuseProtection.AddressKey(HttpContext);
        var retrySeconds = await throttle.AcquireAsync(CredentialAction.Login, address, normalizedEmail, cancellationToken);
        if (retrySeconds > 0)
        {
            AbuseProtection.Rejected(HttpContext, "login", retrySeconds);
            return Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many login attempts.");
        }

        var result = await login.LoginAsync(normalizedEmail, request.Password, cancellationToken);
        return result is null
            ? Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid email or password.")
            : Ok(result);
    }

    [HttpPost("refresh")]
    [CredentialFailureDelay]
    [AllowAnonymous]
    [EnableRateLimiting("session-tokens")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [EndpointSummary("Rotate the refresh token and obtain a new access token")]
    [EndpointDescription("Serialize refresh requests. Reusing a consumed token revokes the entire session.")]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<TokenResponse>> Refresh(RefreshTokenRequest request, CancellationToken cancellationToken)
    {
        var result = await sessions.RefreshAsync(request.RefreshToken, cancellationToken);
        return result is null
            ? Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid refresh token.")
            : Ok(result);
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    [EnableRateLimiting("session-tokens")]
    [EndpointSummary("End the session identified by a refresh token")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Logout(RefreshTokenRequest request, CancellationToken cancellationToken)
    {
        await sessions.LogoutAsync(request.RefreshToken, cancellationToken);
        return NoContent();
    }

    [HttpPost("logout-all")]
    [Authorize]
    [EndpointSummary("End all sessions for the authenticated user")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> LogoutAll(CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Unauthorized();
        }

        await sessions.LogoutAllAsync(userId, cancellationToken);
        return NoContent();
    }

    [HttpGet("me")]
    [Authorize]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [EndpointSummary("Get the authenticated account profile")]
    [ProducesResponseType<AccountProfile>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<AccountProfile> Me() =>
        currentUser.Profile is { } profile ? Ok(profile) : Unauthorized();
}
