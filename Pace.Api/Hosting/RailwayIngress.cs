using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;

namespace Pace.Api.Hosting;

/// <summary>Opt-in transport boundary for Railway edge TLS and its private encrypted network.</summary>
public sealed class RailwayIngress : IDisposable
{
    private static readonly object TransportKey = new();
    private readonly string publicHost;
    private readonly SlidingWindowRateLimiter requestBudget = new(new()
    {
        PermitLimit = 120,
        Window = TimeSpan.FromMinutes(1),
        SegmentsPerWindow = 6,
        QueueLimit = 0
    });
    private readonly ConcurrencyLimiter concurrentRequests = new(new() { PermitLimit = 16, QueueLimit = 0 });

    private RailwayIngress(string publicHost) => this.publicHost = publicHost;

    public static bool Configure(WebApplicationBuilder builder)
    {
        var settings = builder.Configuration;
        if (!settings.GetValue<bool>("RailwayIngress:Enabled"))
        {
            return false;
        }

        var publicHost = settings["RAILWAY_PUBLIC_DOMAIN"];
        var hosts = settings["AllowedHosts"]?.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (!builder.Environment.IsEnvironment("RemoteDevelopment") ||
            !Guid.TryParse(settings["RAILWAY_ENVIRONMENT_ID"], out _) ||
            !Guid.TryParse(settings["RAILWAY_SERVICE_ID"], out _) ||
            !string.IsNullOrWhiteSpace(settings["RAILWAY_TCP_PROXY_DOMAIN"]) ||
            string.IsNullOrWhiteSpace(settings["PORT"]) ||
            string.IsNullOrWhiteSpace(publicHost) || Uri.CheckHostName(publicHost) != UriHostNameType.Dns ||
            !publicHost.EndsWith(".up.railway.app", StringComparison.OrdinalIgnoreCase) ||
            hosts is not { Length: 2 } ||
            !hosts.Contains(publicHost, StringComparer.OrdinalIgnoreCase) ||
            !hosts.Contains("healthcheck.railway.app", StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Railway ingress requires RemoteDevelopment, Railway service metadata, and exact public and healthcheck hosts.");
        }

        if (!string.IsNullOrWhiteSpace(settings["ReverseProxy:KnownProxies"]) ||
            !string.IsNullOrWhiteSpace(settings["ReverseProxy:KnownNetworks"]))
        {
            throw new InvalidOperationException("Railway ingress cannot be combined with trusted forwarding peers.");
        }

        builder.Services.AddSingleton(_ => new RailwayIngress(publicHost));
        builder.Services.PostConfigure<ForwardedHeadersOptions>(options => options.ForwardedHeaders = ForwardedHeaders.None);
        return true;
    }

    public static void UseRailwayTransport(WebApplication app)
    {
        var ingress = app.Services.GetRequiredService<RailwayIngress>();
        app.Use(async (context, next) =>
        {
            var host = context.Request.Host.Host;
            if (string.Equals(host, ingress.publicHost, StringComparison.OrdinalIgnoreCase))
            {
                context.Items[TransportKey] = true;
                context.Response.Headers.StrictTransportSecurity = "max-age=2592000";
            }
            else if (!string.Equals(host, "healthcheck.railway.app", StringComparison.OrdinalIgnoreCase) ||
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
                context.Response.Headers.RetryAfter = "60";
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
