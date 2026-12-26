using Pace.Infrastructure.Persistence;

namespace Pace.Api;

internal sealed class FinancialNotificationWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<FinancialNotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromMinutes(1);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var schedule = scope.ServiceProvider.GetRequiredService<FinancialNotificationSchedule>();
                var owners = await schedule.DueAsync(stoppingToken);
                foreach (var owner in owners)
                {
                    try
                    {
                        await schedule.RunDueAsync(owner, stoppingToken);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning(ex, "Financial notification check failed. Deferring retry.");
                        await schedule.RetryLaterAsync(owner, stoppingToken);
                    }
                }

                if (owners.Count == FinancialNotificationSchedule.BatchSize)
                    delay = TimeSpan.FromSeconds(1);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Financial notification polling failed.");
            }

            await Task.Delay(delay, clock, stoppingToken);
        }
    }
}
