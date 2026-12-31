using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using Pace.Application.Accounts;
using Pace.Infrastructure.Persistence;
using Pace.Infrastructure.Persistence.Configurations;
using Pace.Infrastructure.Security;

namespace Pace.Tests;

public sealed partial class LoginAuthenticationTests
{
    [Fact]
    public void Counter_key_is_required_and_independent()
    {
        var settings = Settings();
        Assert.Throws<InvalidOperationException>(() => new CounterKey(Config(settings)));
        settings["SecurityCounters:HmacKey"] = settings["Jwt:SigningKey"];
        Assert.Throws<InvalidOperationException>(() => new CounterKey(Config(settings)));
    }

    [RegistrationMySqlFact]
    public async Task Credential_counters_survive_restart_and_charge_both_windows_atomically()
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
            await ExerciseCounters(connection.ConnectionString);
        }
        finally
        {
            await using var drop = new MySqlCommand($"DROP DATABASE `{name}`", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task ExerciseCounters(string connection)
    {
        var settings = Settings();
        settings["SecurityCounters:HmacKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var subject = Account("limited", true);
        var other = Account("other", true);
        var store = new TestLoginStore(subject, other);
        var url = new Uri("http://api.dailypace.com.ng");
        await using (var first = await StartAsync(store, settings, railway: true, counterConnection: connection))
        await using (var second = await StartAsync(store, settings, railway: true, counterConnection: connection))
        {
            using var left = first.GetTestClient();
            using var right = second.GetTestClient();
            left.BaseAddress = right.BaseAddress = url;
            var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(async i =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, i % 2 == 0 ? "/api/web-session" : "/api/auth/login");
                request.Headers.Add("Origin", "https://dailypace.com.ng");
                request.Headers.Add("X-Forwarded-For", $"192.0.2.{i}");
                request.Content = JsonContent.Create(new { email = i % 2 == 0 ? subject.Email.ToUpperInvariant() : subject.Email,
                    password = "incorrect-password" });
                using var response = await (i % 2 == 0 ? left : right).SendAsync(request);
                return response.StatusCode;
            }));
            Assert.Equal(8, responses.Count(x => x == HttpStatusCode.Unauthorized));
            Assert.Equal(4, responses.Count(x => x == HttpStatusCode.TooManyRequests));
        }

        await using var restarted = await StartAsync(store, settings, railway: true, counterConnection: connection);
        using var client = restarted.GetTestClient();
        client.BaseAddress = url;
        using var blocked = await Login(client, subject.Email, Password);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        await using var scope = restarted.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var rows = db.Set<CredentialCounter>().AsNoTracking().Where(x => x.Bucket != 0);
        Assert.Equal(2, await rows.CountAsync());
        Assert.True(await rows.AllAsync(x => x.Attempts == 8 && x.Digest.Length == 64));
        using var allowed = await Login(client, other.Email, Password);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        await db.Database.ExecuteSqlRawAsync("UPDATE CredentialCounters SET ExpiresAt = UTC_TIMESTAMP(6) + INTERVAL 15 SECOND WHERE Bucket = 1");
        using var shortened = await Login(client, subject.Email, Password);
        Assert.InRange(shortened.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 15);

        async Task<int> Attempt(string user, string address)
        {
            await using var unit = restarted.Services.CreateAsyncScope();
            return await unit.ServiceProvider.GetRequiredService<ICredentialBudget>()
                .AcquireAsync(CredentialAction.PasswordChange, address, user, default);
        }
        var changes = await Task.WhenAll(Enumerable.Range(0, 9).Select(i => Attempt(subject.Id.ToString(), $"address-{i}")));
        Assert.Equal(5, changes.Count(x => x == 0));
        for (var i = 0; i < 20; i++)
            Assert.Equal(0, await Attempt($"account-{i}", "single-ip"));
        Assert.True(await Attempt("fresh", "single-ip") > 0);
        for (var i = 0; i < 5; i++)
            Assert.Equal(0, await Attempt("fresh", "other-ip"));

        await db.Database.ExecuteSqlRawAsync("UPDATE CredentialCounters SET ExpiresAt = UTC_TIMESTAMP(6) - INTERVAL 1 SECOND WHERE Bucket <> 0");
        Assert.Equal(2, await PersistentCredentialBudget.SweepAsync(db, 2, 2, default));
        Assert.True(await rows.AnyAsync(x => x.Policy == 2));
        Assert.Equal(0, await Attempt(subject.Id.ToString(), "address-0"));
        using var renewed = await Login(client, subject.Email, Password);
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        Assert.Equal(4, await rows.CountAsync());
        Assert.Equal(2, await db.Set<CredentialCounter>().CountAsync(x => x.Bucket == 0));
        // Fill just the address partition in the disposable schema. New targets must
        // remain uncharged when the address table is at capacity.
        await db.Database.ExecuteSqlRawAsync("DELETE FROM CredentialCounters WHERE Policy = 2 AND Bucket = 2");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO CredentialCounters (Policy, Bucket, Digest, Attempts, ExpiresAt)
            WITH RECURSIVE numbers(n) AS (SELECT 0 UNION ALL SELECT n + 1 FROM numbers WHERE n < 127)
            SELECT 2, 2, CONCAT('fixture-', a.n, '-', b.n), 1, UTC_TIMESTAMP(6) + INTERVAL 45 SECOND
            FROM numbers a CROSS JOIN numbers b WHERE b.n < 64
            """);
        Assert.InRange(await Attempt("unseen", "overflow"), 1, 45);
        Assert.Equal(8192, await rows.CountAsync(x => x.Policy == 2 && x.Bucket == 2));
        Assert.Equal(1, await rows.CountAsync(x => x.Policy == 2 && x.Bucket == 1));
        // More than a sweep batch of older account rows must not hide a free address slot.
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO CredentialCounters (Policy, Bucket, Digest, Attempts, ExpiresAt)
            SELECT 2, 1, Digest, 1, UTC_TIMESTAMP(6) - INTERVAL 10 SECOND
            FROM CredentialCounters WHERE Policy = 2 AND Bucket = 2 LIMIT 70
            """);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE CredentialCounters SET ExpiresAt = UTC_TIMESTAMP(6) - INTERVAL 1 SECOND
            WHERE Policy = 2 AND Bucket = 2 LIMIT 1
            """);
        Assert.Equal(0, await Attempt("unseen", "overflow"));
        Assert.Equal(8192, await rows.CountAsync(x => x.Policy == 2 && x.Bucket == 2));
        await db.Database.ExecuteSqlRawAsync("DELETE FROM CredentialCounters WHERE Policy = 2 AND Bucket = 0");
        await Assert.ThrowsAsync<CredentialBudgetUnavailableException>(() => Attempt("fresh", "address"));
    }
}
