using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MySql.Data.MySqlClient;
using Pace.Application.Accounts;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;

namespace Pace.Tests;

public sealed class MySqlLoginTests
{
    [RegistrationMySqlFact]
    public async Task Concurrent_verified_logins_safely_upgrade_a_legacy_hash()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");

        var services = new ServiceCollection();
        services.AddInfrastructure(connection.ConnectionString);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IAccessTokenService, TestTokens>();
        services.AddScoped<LoginService>();
        services.AddScoped<SessionService>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var email = $"login-{Guid.NewGuid():N}@example.invalid";
        const string password = " fictional password with spaces ";
        var legacyHasher = new PasswordHasher<string>(Options.Create(
            new PasswordHasherOptions { CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV2 }));
        var legacyHash = legacyHasher.HashPassword(email, password);
        var account = new User("Test", "Account", null, email, legacyHash);
        account.VerifyEmail(DateTime.UtcNow);

        try
        {
            database.Users.Add(account);
            await database.SaveChangesAsync();
            var results = await Task.WhenAll(LoginAsync(), LoginAsync());
            Assert.All(results, result => Assert.NotNull(result));
            var saved = await database.Users.AsNoTracking().SingleAsync(item => item.Id == account.Id);
            Assert.True(saved.PasswordHash != legacyHash);
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<string>>();
            Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(email, saved.PasswordHash, password));
        }
        finally
        {
            await database.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM Users WHERE Id = {account.Id}");
        }

        async Task<TokenResponse?> LoginAsync()
        {
            await using var requestScope = provider.CreateAsyncScope();
            return await requestScope.ServiceProvider.GetRequiredService<LoginService>()
                .LoginAsync(User.NormalizeEmail(email), password, default);
        }
    }

    private sealed class TestTokens : IAccessTokenService
    {
        public LoginResponse Create(Guid userId, Guid sessionId) => new("test-only-token", "Bearer", 900);
    }
}
