using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Pace.Api.Hosting;
using Pace.Application.Accounts;

namespace Pace.Api.Authentication;

internal sealed class BrowserSessionAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder, TimeProvider clock, IHostEnvironment environment,
    IServiceProvider services) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "BrowserSession";
    public const string CookieName = "__Host-daily-pace-session";
    public const string CsrfHeader = "X-CSRF-Token";
    public const string InvalidRequest = "Browser request verification failed.";

    public static bool HasSecureTransport(HttpContext context) =>
        context.Request.IsHttps || RailwayIngress.HasEdgeTransport(context);

    public static bool HasAllowedOrigin(HttpRequest request, IHostEnvironment environment)
    {
        var origin = request.Headers.Origin;
        return origin.Count == 1 && (origin[0] is DeploymentHosting.CustomOrigin or DeploymentHosting.VercelOrigin ||
            (environment.IsDevelopment() && origin[0] is ("https://localhost:5173" or "https://localhost:7209")));
    }

    public static CookieOptions CookieSettings(DateTimeOffset? expires = null) => new()
    {
        Path = "/", HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Expires = expires,
        IsEssential = true
    };

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Path.Equals("/api/web-session", StringComparison.OrdinalIgnoreCase) ||
            Request.Cookies.ContainsKey(CookieName))
        {
            Response.OnStarting(() =>
            {
                Response.Headers.CacheControl = "private, no-store";
                return Task.CompletedTask;
            });
        }
        if (Request.Headers.ContainsKey("Authorization") ||
            !Request.Cookies.TryGetValue(CookieName, out var credential) ||
            !BrowserSessionSecrets.IsEncodedSecret(credential))
            return AuthenticateResult.NoResult();

        if (!HasSecureTransport(Context))
            return AuthenticateResult.Fail(InvalidRequest);

        var identity = await services.GetRequiredService<IBrowserSessionStore>()
            .FindAsync(BrowserSessionSecrets.Digest(credential), clock.GetUtcNow().UtcDateTime, Context.RequestAborted);
        if (identity is null)
            return AuthenticateResult.NoResult();

        if (!(HttpMethods.IsGet(Request.Method) || HttpMethods.IsHead(Request.Method) || HttpMethods.IsOptions(Request.Method)))
        {
            var csrf = Request.Headers[CsrfHeader];
            if (!HasAllowedOrigin(Request, environment) || csrf.Count != 1 ||
                !BrowserSessionSecrets.VerifyCsrf(credential, csrf[0]))
                return AuthenticateResult.Fail(InvalidRequest);
        }

        var current = services.GetRequiredService<AuthenticationSetup.CurrentUser>();
        current.Profile = identity.Profile;
        current.SessionId = identity.SessionId;
        current.BrowserSession = new(identity.Profile, BrowserSessionSecrets.Csrf(credential),
            new DateTimeOffset(identity.ExpiresAt, TimeSpan.Zero));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("sub", identity.Profile.Id.ToString("D")), new Claim("sid", identity.SessionId.ToString("D"))],
            SchemeName));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.CacheControl = "private, no-store";
        var result = await HandleAuthenticateOnceAsync();
        Response.StatusCode = result.Failure is null ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden;
    }
}
