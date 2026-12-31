using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pace.Application.Accounts;
using Pace.Infrastructure.Persistence;
using Pace.Infrastructure.Persistence.Configurations;

namespace Pace.Infrastructure.Security;

public static class CredentialCounterSetup
{
    public static IServiceCollection AddPersistentCredentialCounters(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton(new CounterKey(config));
        services.Replace(ServiceDescriptor.Scoped<ICredentialBudget, PersistentCredentialBudget>());
        services.AddHostedService<CounterCleanup>();
        return services;
    }
}

internal sealed class CounterKey
{
    private readonly byte[] key = new byte[32];

    public CounterKey(IConfiguration config)
    {
        var encoded = config["SecurityCounters:HmacKey"] ?? "";
        if (!Convert.TryFromBase64String(encoded, key, out var size) || size != key.Length ||
            key.All(b => b == key[0]) || config.GetSection("EmailOutbox:Keys").GetChildren()
                .Select(x => x.Value).Append(config["EmailVerification:HmacKey"]).Append(config["Jwt:SigningKey"])
                .Append(config["WebPush:PrivateKey"]).Any(Matches))
            throw new InvalidOperationException("SecurityCounters:HmacKey requires an independent 32-byte Base64 key.");
    }

    private bool Matches(string? value)
    {
        Span<byte> decoded = stackalloc byte[32];
        return value != null && Convert.TryFromBase64String(value.Replace('-', '+').Replace('_', '/').PadRight(44, '='),
            decoded, out var length) && length == key.Length && CryptographicOperations.FixedTimeEquals(decoded, key);
    }

    public string Digest(int policy, int bucket, string value) =>
        Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"pace-credential-v1/{policy}/{bucket}/{value}")));
}

internal sealed class PersistentCredentialBudget(PaceDbContext db, CounterKey key,
    ILogger<PersistentCredentialBudget> logger) : ICredentialBudget
{
    public async Task<int> AcquireAsync(CredentialAction action, string address, string account, CancellationToken token)
    {
        try
        {
            return await AdmitAsync(action, address, account, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // Never retry a possibly committed charge, fall back locally or log identifiers.
            logger.LogError("Credential counter storage unavailable.");
            throw new CredentialBudgetUnavailableException();
        }
    }

    private async Task<int> AdmitAsync(CredentialAction action, string address, string account, CancellationToken ct)
    {
        var (accountLimit, addressLimit) = action switch
        {
            CredentialAction.Login => (8, 30),
            CredentialAction.PasswordChange => (5, 20),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        var policy = (int)action;
        var target = key.Digest(policy, 1, account);
        var source = key.Digest(policy, 2, address);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        // One seeded mutex per action serializes only the short two-bucket admission.
        // This also covers missing keys and capacity checks, without gap locks.
        await LockAsync(db, policy, ct);
        var now = await db.Database.SqlQueryRaw<DateTime>("SELECT UTC_TIMESTAMP(6) AS Value").SingleAsync(ct);
        await SweepAsync(db, policy, 64, ct);
        var rows = db.Set<CredentialCounter>().AsNoTracking().Where(x => x.Policy == policy);
        var pair = await rows.Where(x => (x.Bucket == 1 && x.Digest == target) ||
            (x.Bucket == 2 && x.Digest == source)).ToListAsync(ct);
        var retry = Math.Max(await Delay(1, accountLimit, 16384), await Delay(2, addressLimit, 8192));
        if (retry == 0)
        {
            await Charge(1, target);
            await Charge(2, source);
        }
        await tx.CommitAsync(ct);
        return retry;

        async Task<int> Delay(int bucket, int limit, int capacity)
        {
            var row = pair.SingleOrDefault(x => x.Bucket == bucket);
            if (row != null)
                return row.Attempts >= limit && row.ExpiresAt > now ? Seconds(row.ExpiresAt.Value) : 0;
            var occupied = rows.Where(x => x.Bucket == bucket);
            if (await occupied.CountAsync(ct) < capacity) return 0;
            // The bounded sweep may have removed only rows from the other bucket.
            // Reclaim one expired slot here rather than rejecting a valid admission.
            var first = await occupied.MinAsync(x => x.ExpiresAt, ct);
            if (first == null) throw new InvalidOperationException("Counter expiry unavailable.");
            if (first > now) return Seconds(first.Value);
            var removed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM CredentialCounters WHERE Policy = {policy} AND Bucket = {bucket}
                AND ExpiresAt <= {now} ORDER BY ExpiresAt LIMIT 1
                """, ct);
            if (removed != 1) throw new InvalidOperationException("Counter capacity unavailable.");
            return 0;
        }

        int Seconds(DateTime deadline) => Math.Max(1, (int)Math.Ceiling((deadline - now).TotalSeconds));

        async Task Charge(int bucket, string digest)
        {
            var expiry = now.AddMinutes(1);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO CredentialCounters (Policy, Bucket, Digest, Attempts, ExpiresAt)
                VALUES ({policy}, {bucket}, {digest}, 1, {expiry})
                ON DUPLICATE KEY UPDATE
                  Attempts = IF(ExpiresAt <= {now}, 1, Attempts + 1),
                  ExpiresAt = IF(ExpiresAt <= {now}, {expiry}, ExpiresAt)
                """, ct);
        }
    }

    internal static async Task LockAsync(PaceDbContext database, int policy, CancellationToken ct)
    {
        var guard = await database.Set<CredentialCounter>().FromSqlInterpolated($"""
            SELECT * FROM CredentialCounters WHERE Policy = {policy} AND Bucket = 0 AND Digest = '' FOR UPDATE
            """).AsNoTracking().ToListAsync(ct);
        if (guard.Count != 1) throw new InvalidOperationException("Counter policy unavailable.");
    }

    internal static Task<int> SweepAsync(PaceDbContext database, int policy, int batch, CancellationToken ct) =>
        database.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM CredentialCounters
            WHERE Policy = {policy} AND ExpiresAt <= UTC_TIMESTAMP(6) AND Bucket <> 0
            ORDER BY ExpiresAt LIMIT {batch}
            """, ct);
}

internal sealed class CounterCleanup(IServiceScopeFactory scopes, ILogger<CounterCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
                foreach (var action in Enum.GetValues<CredentialAction>())
                {
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, stoppingToken);
                    await PersistentCredentialBudget.LockAsync(db, (int)action, stoppingToken);
                    await PersistentCredentialBudget.SweepAsync(db, (int)action, 512, stoppingToken);
                    await tx.CommitAsync(stoppingToken);
                }
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Credential counter cleanup deferred.");
            }
        }
    }
}
