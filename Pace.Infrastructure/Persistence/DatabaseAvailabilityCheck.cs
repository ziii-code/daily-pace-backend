using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Pace.Infrastructure.Persistence;

public sealed class DatabaseAvailabilityCheck(PaceDbContext database) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await database.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy();
}
