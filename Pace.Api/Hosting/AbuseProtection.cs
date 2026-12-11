using System.Threading.RateLimiting;
using Pace.Application.Accounts;

namespace Pace.Api.Hosting;

public static class AbuseProtection
{
    public static string AddressKey(HttpContext context) =>
        context.RequestServices.GetService<RailwayIngress>() is not null
            ? "shared"
            : context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown";

    public static IServiceCollection AddPaceRateLimiting(this IServiceCollection services, bool railwayIngress)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy("email-verification", context => Partition(context, 30));
            options.AddPolicy("session-tokens", context => Partition(context, 30));
            options.AddPolicy("password-reset", context => Partition(context, 30));
            options.AddPolicy("profile-picture", context => Partition(context, 6));
        });
        return services;

        RateLimitPartition<string> Partition(HttpContext context, int permits)
        {
            var key = railwayIngress
                ? context.RequestServices.GetRequiredService<ICurrentUser>().UserId?.ToString("N") ?? "anonymous"
                : AddressKey(context);
            return RateLimitPartition.GetSlidingWindowLimiter(key, _ => new()
            {
                PermitLimit = permits,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueLimit = 0
            });
        }
    }
}
