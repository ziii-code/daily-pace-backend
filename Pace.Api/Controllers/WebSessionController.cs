using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pace.Api.Authentication;
using Pace.Api.Hosting;
using Pace.Application.Accounts;
using AccountUser = Pace.Domain.Entities.User;

namespace Pace.Api.Controllers;

[ApiController]
[Route("api/web-session")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class WebSessionController(LoginService login, ICredentialBudget throttle,
    SessionService sessions, IHostEnvironment environment) : ControllerBase
{
    [HttpPost]
    [CredentialFailureDelay]
    [AllowAnonymous]
    [EndpointSummary("Sign in to the browser and issue an HttpOnly session cookie")]
    [ProducesResponseType<BrowserSessionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<BrowserSessionResponse>> Login(LoginRequest request, CancellationToken token)
    {
        if (!IsWebWrite())
            return StatusCode(StatusCodes.Status403Forbidden);
        if (!AccountUser.IsValidEmail(request.Email.Trim()))
        {
            ModelState.AddModelError(nameof(request.Email), "Enter a valid email address.");
            return ValidationProblem(ModelState);
        }

        var email = AccountUser.NormalizeEmail(request.Email);
        var retrySeconds = await throttle.AcquireAsync(CredentialAction.Login, AbuseProtection.AddressKey(HttpContext), email, token);
        if (retrySeconds > 0)
        {
            AbuseProtection.Rejected(HttpContext, "login", retrySeconds);
            return Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "Too many login attempts.");
        }

        var issue = await login.LoginBrowserAsync(email, request.Password, token);
        if (issue is null)
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid email or password.");

        Response.Cookies.Append(BrowserSessionAuthentication.CookieName, issue.Credential,
            BrowserSessionAuthentication.CookieSettings(issue.Session.ExpiresAt));
        return Ok(issue.Session);
    }

    [HttpGet]
    [Authorize(AuthenticationSchemes = BrowserSessionAuthentication.SchemeName)]
    [EndpointSummary("Restore the browser account and session-bound CSRF token")]
    [ProducesResponseType<BrowserSessionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult<BrowserSessionResponse> Restore([FromServices] AuthenticationSetup.CurrentUser current) =>
        current.BrowserSession is { } session ? Ok(session) : Unauthorized();

    [HttpDelete]
    [AllowAnonymous]
    [EndpointSummary("Revoke the current browser session and clear its cookie")]
    [EndpointDescription("Requires the exact web origin and a CSRF token when a live cookie session exists.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Logout([FromServices] AuthenticationSetup.CurrentUser current, CancellationToken token)
    {
        if (!IsWebWrite())
            return StatusCode(StatusCodes.Status403Forbidden);

        var result = await HttpContext.AuthenticateAsync(BrowserSessionAuthentication.SchemeName);
        if (result.Failure is not null)
            return StatusCode(StatusCodes.Status403Forbidden);

        if (result.Succeeded && current.UserId is { } userId && current.SessionId is { } sessionId)
            await sessions.LogoutBrowserAsync(userId, sessionId, token);

        Response.Cookies.Delete(BrowserSessionAuthentication.CookieName, BrowserSessionAuthentication.CookieSettings());
        return NoContent();
    }

    private bool IsWebWrite() => !Request.Headers.ContainsKey("Authorization") &&
        BrowserSessionAuthentication.HasSecureTransport(HttpContext) &&
        BrowserSessionAuthentication.HasAllowedOrigin(Request, environment);
}
