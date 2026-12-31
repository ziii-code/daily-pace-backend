using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.JsonWebTokens;
using Pace.Application.Accounts;
using Pace.Infrastructure.Security;

namespace Pace.Api.Authentication;

public static class AuthenticationSetup
{
    public static IServiceCollection AddPaceAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var tokens = new JwtAccessTokenService(configuration, TimeProvider.System);
        services.AddSingleton<IAccessTokenService>(tokens);
        services.AddSingleton<ICredentialBudget, LocalCredentialBudget>();
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<PasswordChangeThrottle>();
        services.AddScoped<LoginService>();
        services.AddScoped<PasswordChangeService>();
        services.AddScoped<SessionService>();
        services.AddScoped<UserProfileService>();
        services.AddScoped<UserPreferencesService>();
        services.AddScoped<CurrentUser>();
        services.AddScoped<ICurrentUser>(provider => provider.GetRequiredService<CurrentUser>());
        services.AddAuthentication("PaceAuthentication")
            .AddPolicyScheme("PaceAuthentication", "Daily Pace authentication", options =>
            {
                options.ForwardDefaultSelector = context =>
                    !context.Request.Headers.ContainsKey("Authorization") &&
                    (context.Request.Path.Equals("/api/web-session", StringComparison.OrdinalIgnoreCase) ||
                     context.Request.Path.StartsWithSegments("/api") &&
                     context.Request.Cookies.ContainsKey(BrowserSessionAuthentication.CookieName))
                        ? BrowserSessionAuthentication.SchemeName
                        : JwtBearerDefaults.AuthenticationScheme;
            })
            .AddScheme<AuthenticationSchemeOptions, BrowserSessionAuthentication>(BrowserSessionAuthentication.SchemeName, _ => { })
            .AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.SaveToken = false;
            options.IncludeErrorDetails = false;
            options.TokenValidationParameters = tokens.CreateValidationParameters();
            options.Events = new JwtBearerEvents { OnTokenValidated = ValidateAccountAsync };
        });
        services.AddAuthorization(options =>
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        return services;
    }

    private static async Task ValidateAccountAsync(TokenValidatedContext context)
    {
        var subject = context.Principal?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
        var session = context.Principal?.FindFirst("sid")?.Value;
        if (!Guid.TryParseExact(subject, "D", out var id) || id == Guid.Empty ||
            !Guid.TryParseExact(session, "D", out var sessionId) || sessionId == Guid.Empty)
        {
            context.Fail("Invalid token subject.");
            return;
        }

        var services = context.HttpContext.RequestServices;
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var profile = await services.GetRequiredService<ISessionStore>()
            .FindEligibleProfileAsync(id, sessionId, now, context.HttpContext.RequestAborted);
        if (profile is null)
        {
            context.Fail("Account unavailable.");
            return;
        }

        var current = services.GetRequiredService<CurrentUser>();
        current.Profile = profile;
        current.SessionId = sessionId;
    }

    public sealed class CurrentUser : ICurrentUser
    {
        public Guid? UserId => Profile?.Id;
        public Guid? SessionId { get; set; }
        public AccountProfile? Profile { get; set; }
        public BrowserSessionResponse? BrowserSession { get; set; }
    }
}
