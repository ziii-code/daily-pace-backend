using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySql.Data.MySqlClient;
using Pace.Application.Accounts;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;

namespace Pace.Tests;

public sealed class MySqlRegistrationTests
{
    private const string TestDatabase = "pace_registration_test";

    [RegistrationMySqlFact]
    public async Task Concurrent_case_variants_save_one_account_with_a_verifiable_hash()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(
            connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp &&
            connection.Database == TestDatabase,
            $"Registration tests require TCP loopback and the dedicated {TestDatabase} database.");

        var services = new ServiceCollection();
        var logs = new RegistrationLogs();
        services.AddLogging(builder => builder.AddProvider(logs));
        services.AddInfrastructure(connection.ConnectionString);
        services.AddScoped<RegistrationService>();
        await using var provider = services.BuildServiceProvider();
        await using var verificationScope = provider.CreateAsyncScope();
        var context = verificationScope.ServiceProvider.GetRequiredService<PaceDbContext>();

        var email = $"registration-{Guid.NewGuid():N}@example.invalid";
        var normalizedEmail = email.ToUpperInvariant();
        const string password = " example password ";

        try
        {
            var results = await Task.WhenAll(
                RegisterAsync(provider, email, password),
                RegisterAsync(provider, normalizedEmail, password));

            var success = Assert.Single(results, result => result.Account is not null);
            Assert.Single(results, result => result.EmailConflict);
            var user = await context.Users.SingleAsync(user => user.NormalizedEmail == normalizedEmail);
            Assert.Equal(success.Account!.Id, user.Id);
            Assert.Contains(logs.Messages, m => m.StartsWith("Database write failed (", StringComparison.Ordinal));
            Assert.False(logs.Messages.Any(message =>
                message.Contains(email, StringComparison.OrdinalIgnoreCase) || message.Contains(password) ||
                message.Contains(user.PasswordHash)), "Registration logs exposed account data.");
            Assert.False(user.IsEmailVerified);
            var preferences = await context.UserPreferences.SingleAsync(settings => settings.UserId == user.Id);
            Assert.Equal("system", preferences.Theme);
            Assert.Equal(preferences.CreatedAt, preferences.UpdatedAt);
            Assert.Equal("Ada", user.DisplayName);
            Assert.True(user.PasswordHash != password, "The persisted value must be a hash.");
            var hasher = verificationScope.ServiceProvider.GetRequiredService<IPasswordHasher<string>>();
            Assert.Equal(PasswordVerificationResult.Success,
                hasher.VerifyHashedPassword(user.Email, user.PasswordHash, password));
            Assert.Equal(PasswordVerificationResult.Failed,
                hasher.VerifyHashedPassword(user.Email, user.PasswordHash, password.Trim()));
        }
        finally
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM Users WHERE NormalizedEmail = {normalizedEmail}");
        }
    }

    private sealed class RegistrationLogs : ILoggerProvider, ILogger
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Messages = new();
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error,
            Func<TState, Exception?, string> format) => Messages.Enqueue(format(state, error) + error);
    }

    private static async Task<RegistrationResult> RegisterAsync(
        IServiceProvider provider, string email, string password)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<RegistrationService>()
            .RegisterAsync(new RegistrationRequest
            {
                FirstName = "Ada",
                LastName = "Lovelace",
                Email = email,
                Password = password,
                ConfirmPassword = password
            });
    }
}

internal sealed class RegistrationMySqlFactAttribute : FactAttribute
{
    public const string ConnectionVariable = "PACE_REGISTRATION_TEST_MYSQL_CONNECTION_STRING";

    public RegistrationMySqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)))
        {
            Skip = $"Set {ConnectionVariable} explicitly to run the dedicated registration database test.";
        }
    }
}
