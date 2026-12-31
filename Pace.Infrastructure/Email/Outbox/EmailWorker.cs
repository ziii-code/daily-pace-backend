using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pace.Application.Accounts;
using Pace.Infrastructure.Persistence;

namespace Pace.Infrastructure.Email.Outbox;

public static class EmailSetup
{
    public static IServiceCollection AddDurableEmail(this IServiceCollection services, IConfiguration config)
    {
        var options = EmailOptions.Read(config);
        if (config["EmailOutbox:Enabled"] == null)
            throw new InvalidOperationException("Set EmailOutbox:Enabled explicitly.");
        var hmac = new byte[128];
        var configured = Convert.TryFromBase64String(config["EmailVerification:HmacKey"] ?? "", hmac, out int size);
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(hmac);
        if (!configured || size < 32)
            throw new InvalidOperationException("Durable email requires the OTP HMAC key.");
        services.AddSingleton(options);
        services.AddSingleton(new EmailProtection(config));
        services.AddScoped<ITransactionalEmail, TransactionalEmail>();
        services.AddScoped<IEmailIntake, EmailIntake>();
        services.AddScoped<IEmailTransport, EmailTransport>();
        services.AddScoped<EmailDispatcher>();
        services.AddHostedService<EmailWorker>();
        return services;
    }
}

internal sealed class EmailWorker(IServiceScopeFactory scopes, TimeProvider clock, EmailOptions options,
    ILogger<EmailWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) logger.LogWarning("Email dispatch is paused.");
        var maintenance = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = clock.GetUtcNow().UtcDateTime;
                if (now >= maintenance)
                {
                    await MaintainAsync(stoppingToken);
                    maintenance = now.AddMinutes(1);
                }
                if (options.Enabled)
                {
                    await PollAsync<EmailRequest>(stoppingToken);
                    await PollAsync<OutgoingEmail>(stoppingToken);
                }
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Email worker polling failed. Check schema, grants and configuration.");
            }
            await Task.Delay(TimeSpan.FromSeconds(options.PollSeconds), clock, stoppingToken);
        }
    }

    internal async Task PollAsync<T>(CancellationToken ct) where T : EmailWork
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;
        var ids = await db.Set<T>().Where(x => x.CompletedAt == null && x.AvailableAt <= now)
            .OrderBy(x => x.AvailableAt).ThenBy(x => x.Id).Take(options.BatchSize).Select(x => x.Id).ToListAsync(ct);
        await Parallel.ForEachAsync(ids, new ParallelOptions
        {
            MaxDegreeOfParallelism = options.MaxConcurrency, CancellationToken = ct
        }, async (id, token) =>
        {
            try
            {
                await using var item = scopes.CreateAsyncScope();
                var services = item.ServiceProvider;
                if (typeof(T) == typeof(OutgoingEmail) && await services.GetRequiredService<PaceDbContext>()
                    .Set<EmailCapacity>().AnyAsync(x => x.Id == EmailCapacity.Deliveries && x.PausedUntil > now, token))
                    return;
                await services.GetRequiredService<EmailDispatcher>().ProcessAsync<T>(id, token);
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                logger.LogWarning("Email work interrupted. Outstanding leases will be recovered.");
            }
        });
    }

    internal async Task MaintainAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;
        // Serialize reconciliation against transactional reservations and releases.
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct))
        {
            var counters = await db.Set<EmailCapacity>()
                .FromSqlRaw("SELECT * FROM EmailCapacityCounters ORDER BY Id FOR UPDATE").ToListAsync(ct);
            if (counters.Count != 3) throw new InvalidOperationException();
            foreach (var counter in counters)
            {
                var queue = counter.Id;
                var pending = queue == EmailCapacity.Deliveries
                    ? db.Set<OutgoingEmail>().Where(x => x.CompletedAt == null).Select(x => x.CreatedAt)
                    : db.Set<EmailRequest>().Where(x => x.CompletedAt == null && x.Purpose == (EmailPurpose)queue)
                        .Select(x => x.CreatedAt);
                var count = await pending.CountAsync(ct);
                var oldest = await pending.OrderBy(t => t).FirstOrDefaultAsync(ct);
                var seconds = count == 0 ? 0 : Math.Max(0, (long)(now - oldest).TotalSeconds);
                if (counter.Active != count) logger.LogWarning("Reconciled email capacity for queue {Queue}", queue);
                counter.Active = count;
                logger.LogInformation("Email queue {Queue} depth {Depth} oldest seconds {Seconds}", queue, count, seconds);
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        await Clean<EmailRequest>();
        await Clean<OutgoingEmail>();

        async Task Clean<T>() where T : EmailWork
        {
            // Purge expired work even when sending has been paused. Never take an active lease.
            var expired = await db.Set<T>().Where(x => x.CompletedAt == null && x.ExpiresAt <= now &&
                    x.AvailableAt <= now && (x.LeaseExpiresAt == null || x.LeaseExpiresAt <= now))
                .OrderBy(x => x.ExpiresAt).Take(100).Select(x => x.Id).ToListAsync(ct);
            foreach (var id in expired)
            {
                await using var item = scopes.CreateAsyncScope();
                await item.ServiceProvider.GetRequiredService<EmailDispatcher>().ExpireAsync<T>(id, ct);
            }
            var before = now.AddDays(-options.RetentionDays);
            var ids = await db.Set<T>().Where(x => x.CompletedAt < before)
                .OrderBy(x => x.CompletedAt).Take(200).Select(x => x.Id).ToListAsync(ct);
            if (ids.Count > 0)
                await db.Set<T>().Where(x => x.CompletedAt < before && ids.Contains(x.Id)).ExecuteDeleteAsync(ct);
        }
    }
}
