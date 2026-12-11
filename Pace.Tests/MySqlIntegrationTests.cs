using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace Pace.Tests;

public sealed class MySqlIntegrationTests(ITestOutputHelper output)
{
    [LocalMySqlFact]
    public async Task Infrastructure_connects_to_local_pace_db()
    {
        MySqlConnectionStringBuilder connection;
        try
        {
            connection = new MySqlConnectionStringBuilder(
                Environment.GetEnvironmentVariable(LocalMySqlFactAttribute.ConnectionVariable));
        }
        catch (ArgumentException)
        {
            Assert.Fail("The local MySQL test connection string is invalid.");
            return;
        }

        Assert.True(
            connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp &&
            connection.Database == "pace_db",
            "The test requires a TCP connection to pace_db on the literal loopback address 127.0.0.1 or ::1.");

        var services = new ServiceCollection();
        services.AddInfrastructure(connection.ConnectionString);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<PaceDbContext>();

        Assert.Equal("MySql.EntityFrameworkCore", context.Database.ProviderName);
        try
        {
            await context.Database.OpenConnectionAsync();
            await using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT VERSION(), DATABASE()";

            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("pace_db", reader.GetString(1));
            output.WriteLine("MySQL server version: {0}. Selected database: {1}.",
                reader.GetString(0), reader.GetString(1));
        }
        catch (MySqlException exception)
        {
            Assert.Fail($"The read-only MySQL check failed (MySQL error code {exception.Number}).");
        }
    }
}

internal sealed class LocalMySqlFactAttribute : FactAttribute
{
    public const string ConnectionVariable = "PACE_TEST_MYSQL_CONNECTION_STRING";

    public LocalMySqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)))
        {
            Skip = $"Set {ConnectionVariable} explicitly to run the local MySQL test.";
        }
    }
}
