using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MySql.Data.MySqlClient;
using Pace.Application.Accounts;
using Pace.Infrastructure;
using Pace.Infrastructure.Email.Outbox;
using Pace.Infrastructure.Persistence;

namespace Pace.Tests;

public sealed class EmailOutboxTests
{
    private static string Key() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static IConfiguration Settings(string key, string? next = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EmailOutbox:Enabled"] = "true",
            ["EmailOutbox:ActiveKeyId"] = next == null ? "v1" : "v2",
            ["EmailOutbox:Keys:v1"] = key,
            [next == null ? "unused" : "EmailOutbox:Keys:v2"] = next,
            ["EmailVerification:HmacKey"] = Key(),
            ["EmailOutbox:MaxPendingPerPurpose"] = "2",
            ["EmailOutbox:MaxActiveDeliveries"] = "2"
        }).Build();

    [Fact]
    public void Encryption_authenticates_envelope_and_rotates_without_losing_old_keys()
    {
        var key = Key();
        var first = new EmailProtection(Settings(key));
        var rotated = new EmailProtection(Settings(key, Key()));
        var payload = new EmailPayload("example@example.invalid", "test", "123456");
        var row = new OutgoingEmail { Purpose = EmailPurpose.Verification, UserId = Guid.NewGuid() };
        first.Seal(row, payload);
        var nonce = row.Nonce;
        Assert.Equal(payload, rotated.Open(row));
        rotated.Seal(row, payload);
        Assert.Equal("v2", row.KeyId);
        Assert.NotEqual(nonce, row.Nonce);
        Assert.Throws<MissingEmailKeyException>(() => first.Open(row));
        row.UserId = Guid.NewGuid();
        Assert.ThrowsAny<CryptographicException>(() => rotated.Open(row));
        Assert.Throws<InvalidOperationException>(() => new EmailProtection(Settings("invalid")));
        Assert.Throws<InvalidOperationException>(() => new EmailProtection(Settings(key, key)));
        var reused = Settings(key);
        reused["EmailVerification:HmacKey"] = key;
        Assert.Throws<InvalidOperationException>(() => new EmailProtection(reused));
    }

    [Fact]
    public void Provider_delay_is_a_floor_and_retries_do_not_extend_lifetime()
    {
        var now = DateTime.UtcNow;
        var expiry = now.AddMinutes(10);
        foreach (var header in new[] { new RetryConditionHeaderValue(TimeSpan.FromMinutes(2)),
            new RetryConditionHeaderValue(new DateTimeOffset(now.AddMinutes(2))) })
            Assert.Equal(now.AddMinutes(2), EmailDispatcher.Next(now, 1, new(Disposition.Retry, header), expiry));
        Assert.Equal(expiry, EmailDispatcher.Next(now, 1,
            new(Disposition.Retry, new RetryConditionHeaderValue(TimeSpan.FromHours(1))), expiry));
        for (var i = 1; i <= 4; i++)
        {
            var seconds = 15 << (i - 1);
            Assert.InRange((EmailDispatcher.Next(now, i, new(Disposition.Retry), expiry) - now).TotalSeconds,
                seconds, seconds * 1.2);
        }
    }

    [RegistrationMySqlFact]
    public async Task Durable_lifecycle_is_atomic_fenced_and_recoverable()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");
        var name = $"pace_region_test_{Guid.NewGuid():N}";
        await using var admin = new MySqlConnection(connection.ConnectionString);
        await admin.OpenAsync();
        await using var create = new MySqlCommand($"CREATE DATABASE `{name}`", admin);
        await create.ExecuteNonQueryAsync();
        try
        {
            connection.Database = name;
            connection.Pooling = false;
            await DatabaseMigrationCommand.ApplyAsync(connection.ConnectionString, default);
            await Exercise(connection.ConnectionString);
        }
        finally
        {
            await using var drop = new MySqlCommand($"DROP DATABASE `{name}`", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task Exercise(string connection)
    {
        var clock = new VerificationTestClock();
        var transport = new Transport();
        var config = Settings(Key());
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(connection);
        services.AddEmailVerification(config, true);
        services.AddScoped<RegistrationService>();
        services.AddDurableEmail(config);
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IEmailTransport>(transport);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var worker = provider.GetServices<IHostedService>().OfType<EmailWorker>().Single();
        var cipher = provider.GetRequiredService<EmailProtection>();
        var active = db.Set<OutgoingEmail>().AsNoTracking().Where(x => x.CompletedAt == null);
        var requests = db.Set<EmailRequest>().AsNoTracking().Where(x => x.CompletedAt == null);
        var all = db.Set<OutgoingEmail>().AsNoTracking();
        const string email = "test@example.invalid";
        async Task<RegistrationResult> Register(string address)
        {
            await using var unit = provider.CreateAsyncScope();
            return await unit.ServiceProvider.GetRequiredService<IEmailIntake>().RegisterAsync(new RegistrationRequest
            {
                Email = address, FirstName = "Test", LastName = "Account",
                Password = "local-test-password", ConfirmPassword = "local-test-password"
            }, default);
        }
        async Task<bool> Enqueue(EmailPurpose purpose)
        {
            await using var unit = provider.CreateAsyncScope();
            return await unit.ServiceProvider.GetRequiredService<IEmailIntake>().EnqueueAsync(purpose, email, default);
        }
        async Task Dispatch(Guid id)
        {
            await using var unit = provider.CreateAsyncScope();
            await unit.ServiceProvider.GetRequiredService<EmailDispatcher>().ProcessAsync<OutgoingEmail>(id, default);
        }

        Assert.NotNull((await Register(email)).Account);
        Assert.True((await Register(email)).EmailConflict);
        var first = await active.SingleAsync();
        Assert.Equal(0, transport.Calls);
        Assert.Equal(first.ChallengeId, await db.EmailVerificationCodes.Select(x => x.Id).SingleAsync());
        clock.Advance(TimeSpan.FromMinutes(1));
        var admissions = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Enqueue(EmailPurpose.Verification)));
        Assert.Equal(2, admissions.Count(x => x));
        Assert.Equal(2, await requests.CountAsync());
        await Task.WhenAll(worker.PollAsync<EmailRequest>(default), worker.PollAsync<EmailRequest>(default));
        Assert.Empty(await requests.ToListAsync());
        Assert.Equal(2, await active.CountAsync());
        await Assert.ThrowsAsync<EmailCapacityException>(() => Register("rollback@example.invalid"));
        Assert.Equal(1, await db.Users.CountAsync());
        Assert.Equal(2, await db.EmailVerificationCodes.CountAsync());

        await Dispatch(first.Id);
        Assert.Equal(WorkState.Suppressed, (await all.SingleAsync(x => x.Id == first.Id)).Status);
        Assert.Equal(0, transport.Calls);
        var current = await active.SingleAsync();
        var original = cipher.Open(current);
        transport.Result = new(Disposition.Retry, new RetryConditionHeaderValue(TimeSpan.FromMinutes(1)));
        await Task.WhenAll(Dispatch(current.Id), Dispatch(current.Id));
        Assert.Equal(1, transport.Calls);
        var retry = await active.SingleAsync();
        Assert.Equal(original, cipher.Open(retry));
        Assert.Equal(current.ExpiresAt, retry.ExpiresAt);
        Assert.Equal(clock.GetUtcNow().UtcDateTime.AddMinutes(1), retry.AvailableAt);
        clock.Advance(TimeSpan.FromMinutes(1));
        transport.Result = new(Disposition.Accepted);
        await Dispatch(current.Id);
        Assert.Equal(2, transport.Calls);
        Assert.Empty(await active.ToListAsync());
        Assert.True(await all.AllAsync(x => x.Ciphertext == null && x.Tag == null && x.Nonce == null));
        Assert.True(await scope.ServiceProvider.GetRequiredService<EmailVerificationService>()
            .VerifyAsync(email, original.Code!, default));
        Assert.True(await Enqueue(EmailPurpose.Recovery));
        await worker.PollAsync<EmailRequest>(default);
        var reset = await active.SingleAsync();
        var recovery = scope.ServiceProvider.GetRequiredService<PasswordResetService>();
        var grant = await recovery.VerifyAsync(email, cipher.Open(reset).Code!, default);
        Assert.NotNull(grant);
        await Dispatch(reset.Id);
        Assert.Equal(2, transport.Calls);
        // A failed notice reservation must roll back the credential and grant consumption.
        var previousHash = await db.Users.AsNoTracking().Select(x => x.PasswordHash).SingleAsync();
        await db.Database.ExecuteSqlRawAsync("UPDATE EmailCapacityCounters SET Active = 2 WHERE Id = 3");
        await Assert.ThrowsAsync<EmailCapacityException>(() =>
            recovery.ResetAsync(grant.ResetToken, "new-local-password", default));
        Assert.True(previousHash == await db.Users.AsNoTracking().Select(x => x.PasswordHash).SingleAsync());
        await worker.MaintainAsync(default);
        Assert.True(await recovery.ResetAsync(grant.ResetToken, "new-local-password", default));
        var changed = await active.SingleAsync();
        Assert.Equal(EmailPurpose.PasswordChanged, changed.Purpose);
        var past = clock.GetUtcNow().UtcDateTime.AddMinutes(-1);
        await active.ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, WorkState.Leased)
            .SetProperty(x => x.LeaseId, Guid.NewGuid()).SetProperty(x => x.LeaseExpiresAt, past));
        await worker.PollAsync<OutgoingEmail>(default);
        Assert.Equal(3, transport.Calls);
        Assert.Empty(await active.ToListAsync());

        await Register("lost@example.invalid");
        await active.ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, WorkState.Sending)
            .SetProperty(x => x.LeaseId, Guid.NewGuid()).SetProperty(x => x.LeaseExpiresAt, past));
        await worker.PollAsync<OutgoingEmail>(default);
        Assert.Equal(3, transport.Calls);
        Assert.Equal(1, await all.CountAsync(x => x.Status == WorkState.Ambiguous && x.Ciphertext == null &&
            x.Tag == null && x.KeyId == null && x.Nonce == null && x.LeaseId == null));
        await Register("late@example.invalid");
        clock.Advance(TimeSpan.FromSeconds(571));
        await worker.PollAsync<OutgoingEmail>(default);
        Assert.Equal(3, transport.Calls);
        Assert.Empty(await active.ToListAsync());
        await Register("retry@example.invalid");
        transport.Result = new(Disposition.Retry);
        for (var i = 0; i < 6; i++)
        {
            await worker.PollAsync<OutgoingEmail>(default);
            if (await active.SingleOrDefaultAsync() is { } pending)
                clock.Advance(pending.AvailableAt - clock.GetUtcNow().UtcDateTime);
        }
        Assert.Equal(8, transport.Calls);
        Assert.Empty(await active.ToListAsync());
        Assert.True(await Enqueue(EmailPurpose.Recovery));
        clock.Advance(TimeSpan.FromMinutes(2));
        await worker.PollAsync<EmailRequest>(default);
        Assert.Empty(await requests.ToListAsync());
        Assert.Empty(await active.ToListAsync());
        await Register("ambiguous@example.invalid");
        transport.Result = new(Disposition.Ambiguous);
        await worker.PollAsync<OutgoingEmail>(default);
        clock.Advance(TimeSpan.FromMinutes(2));
        await worker.PollAsync<OutgoingEmail>(default);
        Assert.Equal(9, transport.Calls);
        Assert.Equal(2, await all.CountAsync(x => x.Status == WorkState.Ambiguous && x.Ciphertext == null &&
            x.Tag == null && x.KeyId == null && x.Nonce == null && x.LeaseId == null));
        await Register("pause@example.invalid");
        transport.Result = new(Disposition.Pause);
        await worker.PollAsync<OutgoingEmail>(default);
        await Register("paused@example.invalid");
        await worker.PollAsync<OutgoingEmail>(default);
        Assert.Equal(10, transport.Calls);
        Assert.Equal(2, await active.CountAsync());
        clock.Advance(TimeSpan.FromMinutes(11));
        await worker.MaintainAsync(default);
        Assert.Empty(await active.ToListAsync());
        Assert.Equal(10, transport.Calls);
        await db.Database.ExecuteSqlRawAsync("UPDATE EmailCapacityCounters SET Active = 42");
        clock.Advance(TimeSpan.FromDays(8));
        await worker.MaintainAsync(default);
        Assert.True(await db.Set<EmailCapacity>().AllAsync(x => x.Active == 0));
        Assert.Empty(await all.ToListAsync());
        Assert.Empty(await db.Set<EmailRequest>().ToListAsync());
    }

    private sealed class Transport : IEmailTransport
    {
        public int Calls;
        public SendResult Result = new(Disposition.Accepted);
        public Task<SendResult> SendAsync(OutgoingEmail row, EmailPayload payload, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(Result);
        }
    }
}
