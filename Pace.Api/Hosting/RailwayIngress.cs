using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;

namespace Pace.Api.Hosting;

/// <summary>Opt-in transport boundary for Railway edge TLS and its private encrypted network.</summary>
public sealed class RailwayIngress : IDisposable
{
    private static readonly object TransportKey = new();
    private const string HealthHost = "healthcheck.railway.app";
    private readonly HashSet<string> apiHosts;

    private static bool IsApiHost(string host) =>
        host.Equals("api.dailypace.com.ng", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("daily-pace-backend-production.up.railway.app", StringComparison.OrdinalIgnoreCase);
    private readonly SlidingWindowRateLimiter requestBudget = new(new()
    {
        PermitLimit = 120,
        Window = TimeSpan.FromMinutes(1),
        SegmentsPerWindow = 6,
        QueueLimit = 0
    });
    private readonly ConcurrencyLimiter concurrentRequests = new(new() { PermitLimit = 16, QueueLimit = 0 });

    private RailwayIngress(string[] hosts) =>
        apiHosts = hosts.Where(IsApiHost).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool Configure(WebApplicationBuilder builder)
    {
        var settings = builder.Configuration;
        if (!settings.GetValue<bool>("RailwayIngress:Enabled"))
        {
            return false;
        }

        var publicHost = settings["RAILWAY_PUBLIC_DOMAIN"];
        var hosts = settings["AllowedHosts"]?.Split(';', StringSplitOptions.TrimEntries);
        if (!builder.Environment.IsEnvironment("RemoteDevelopment") ||
            !Guid.TryParse(settings["RAILWAY_ENVIRONMENT_ID"], out _) ||
            !Guid.TryParse(settings["RAILWAY_SERVICE_ID"], out _) ||
            !string.IsNullOrWhiteSpace(settings["RAILWAY_TCP_PROXY_DOMAIN"]) ||
            string.IsNullOrWhiteSpace(settings["PORT"]) ||
            string.IsNullOrWhiteSpace(publicHost) || !IsApiHost(publicHost) ||
            hosts is null || hosts.Any(host => !IsApiHost(host) && !host.Equals(HealthHost, StringComparison.OrdinalIgnoreCase)) ||
            hosts.Distinct(StringComparer.OrdinalIgnoreCase).Count() != hosts.Length ||
            !hosts.Contains(publicHost, StringComparer.OrdinalIgnoreCase) ||
            !hosts.Contains(HealthHost, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Railway ingress requires RemoteDevelopment, Railway service metadata, and exact public and healthcheck hosts.");
        }

        if (!string.IsNullOrWhiteSpace(settings["ReverseProxy:KnownProxies"]) ||
            !string.IsNullOrWhiteSpace(settings["ReverseProxy:KnownNetworks"]))
        {
            throw new InvalidOperationException("Railway ingress cannot be combined with trusted forwarding peers.");
        }

        builder.Services.AddSingleton(_ => new RailwayIngress(hosts));
        builder.Services.PostConfigure<ForwardedHeadersOptions>(options => options.ForwardedHeaders = ForwardedHeaders.None);
        return true;
    }

    public static void UseRailwayTransport(WebApplication app)
    {
        var ingress = app.Services.GetRequiredService<RailwayIngress>();
        app.Use(async (context, next) =>
        {
            var host = context.Request.Host.Host;
            if (ingress.apiHosts.Contains(host))
            {
                context.Items[TransportKey] = true;
                context.Response.Headers.StrictTransportSecurity = "max-age=2592000";
            }
            else if (!string.Equals(host, HealthHost, StringComparison.OrdinalIgnoreCase) ||
                !DeploymentHosting.IsHealthProbe(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            await next(context);
        });
    }

    internal static bool HasEdgeTransport(HttpContext context) => context.Items.ContainsKey(TransportKey);

    public static void UseRailwayRequestBudget(WebApplication app)
    {
        var ingress = app.Services.GetRequiredService<RailwayIngress>();
        app.Use(async (context, next) =>
        {
            if (DeploymentHosting.IsHealthProbe(context.Request))
            {
                await next(context);
                return;
            }

            using var concurrent = ingress.concurrentRequests.AttemptAcquire();
            using var ticket = concurrent.IsAcquired ? ingress.requestBudget.AttemptAcquire() : null;
            if (ticket?.IsAcquired != true)
            {
                AbuseProtection.Rejected(context, "infrastructure", ticket is null ? 1 : AbuseProtection.RetrySeconds(ticket));
                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                return;
            }

            await next(context);
        });
    }

    public void Dispose()
    {
        requestBudget.Dispose();
        concurrentRequests.Dispose();
    }
}
