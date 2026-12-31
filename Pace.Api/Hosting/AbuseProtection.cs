using System.Diagnostics.Metrics;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc.Controllers;
using Pace.Application.Accounts;

namespace Pace.Api.Hosting;

public static class AbuseProtection
{
    private static readonly Meter Security = new("Pace.Security");
    private static readonly Counter<long> Rejections = Security.CreateCounter<long>("pace.security.rejections");

    // Only fixed categories reach logs. Never include request URLs, credentials or identifiers.
    internal static void Rejected(HttpContext context, string category, int seconds = 60)
    {
        context.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Rejections.Add(1, new KeyValuePair<string, object?>("category", category));
        // Shed overload without producing an unbounded stream of log entries.
        if (category == "infrastructure") return;
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Pace.Security")
            .LogWarning("Request budget exhausted: {Category}", category);
    }

    internal static int RetrySeconds(RateLimitLease lease) =>
        lease.TryGetMetadata(MetadataName.RetryAfter, out var delay)
            ? Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds)) : 60;

    public static string AddressKey(HttpContext context) =>
        context.RequestServices.GetService<RailwayIngress>() is not null
            ? "shared"
            : context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown";

    public static IServiceCollection AddPaceRateLimiting(this IServiceCollection services, bool railwayIngress)
    {
        services.AddSingleton<EmailThrottle>();
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = (rejection, _) =>
            {
                Rejected(rejection.HttpContext, "endpoint", RetrySeconds(rejection.Lease));
                return ValueTask.CompletedTask;
            };
            if (railwayIngress)
            {
                options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                    !DeploymentHosting.IsHealthProbe(context.Request) &&
                    context.RequestServices.GetRequiredService<ICurrentUser>().UserId is { } id
                        ? Sliding(id.ToString("N"), 90)
                        : RateLimitPartition.GetNoLimiter("anonymous"));
            }
            options.AddPolicy("email-verification", context => Partition(context, 30));
            options.AddPolicy("session-tokens", context => Partition(context, 30));
            options.AddPolicy("password-reset", context => Partition(context, 30));
            options.AddPolicy("profile-picture", context => Partition(context, 6));
        });
        return services;

        RateLimitPartition<string> Partition(HttpContext context, int permits)
        {
            var endpoint = context.GetEndpoint();
            var operation = endpoint?.Metadata.GetMetadata<ControllerActionDescriptor>()?.Id
                ?? "default";
            // Ingress already protects model binding. Charge the shared email endpoint
            // only after the bound target passes its own check, in one locked operation.
            if (railwayIngress && endpoint?.Metadata.GetMetadata<EmailBudgetAttribute>() != null)
                return RateLimitPartition.GetNoLimiter("bound-email");

            // Railway caps new identities at ingress (120/minute). ASP.NET Core reclaims
            // idle partitions. Never merge distinct authenticated users by hash.
            var key = railwayIngress
                ? context.RequestServices.GetRequiredService<ICurrentUser>().UserId?.ToString("N") ?? "anonymous"
                : Bucket(AddressKey(context));
            return Sliding(operation + ":" + key, permits);
        }

        // Process-randomized, fixed key space. Collisions share quota, never add capacity.
        static string Bucket(string key) => (StringComparer.Ordinal.GetHashCode(key) & 0xffff).ToString();

        static RateLimitPartition<string> Sliding(string key, int permits) =>
            RateLimitPartition.GetSlidingWindowLimiter(key, _ => new()
            {
                PermitLimit = permits,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueLimit = 0
            });
    }
}
