using Pace.Infrastructure.Push;

namespace Pace.Api;

internal sealed class PushWorker(IServiceScopeFactory scopes, PushSettings settings, TimeProvider clock,
    ILogger<PushWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Enabled)
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(10);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var count = await scope.ServiceProvider.GetRequiredService<PushDispatcher>().DrainAsync(stoppingToken);
                if (count == PushDispatcher.BatchSize)
                    delay = TimeSpan.FromSeconds(1);
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Web Push polling failed. Pending deliveries will retry.");
            }
            await Task.Delay(delay, clock, stoppingToken);
        }
    }
}
