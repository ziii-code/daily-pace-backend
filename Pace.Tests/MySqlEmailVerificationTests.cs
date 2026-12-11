using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using Pace.Application.Accounts;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;

namespace Pace.Tests;

public sealed class MySqlEmailVerificationTests
{
    [RegistrationMySqlFact]
    public async Task Concurrent_resends_and_verification_are_serialized_in_mysql()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EmailVerification:HmacKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        }).Build();
        var clock = new VerificationTestClock();
        var sender = new CapturingEmailSender();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(connection.ConnectionString);
        services.AddEmailVerification(config, development: true);
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IEmailSender>(sender);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var email = $"verify-{Guid.NewGuid():N}@example.invalid";
        var user = new User("Test", "Account", null, email, "test-hash");

        try
        {
            context.Users.Add(user);
            var preferences = new UserPreferences(user.Id, clock.GetUtcNow().UtcDateTime);
            preferences.SetNotifications(preferences.GetNotifications() with
            {
                NotificationsEnabled = false, PersonalRemindersEnabled = false
            }, clock.GetUtcNow().UtcDateTime);
            context.UserPreferences.Add(preferences);
            await context.SaveChangesAsync();
            var savedPreferences = await context.UserPreferences.AsNoTracking().SingleAsync(item => item.UserId == user.Id);
            Assert.False(savedPreferences.NotificationsEnabled);
            Assert.False(savedPreferences.PersonalRemindersEnabled);
            var protector = provider.GetRequiredService<IVerificationCodeProtector>();
            const string initialCode = "001234";
            var initialId = Guid.NewGuid();
            context.EmailVerificationCodes.Add(new EmailVerificationCode(initialId, user.Id,
                protector.Digest(user.Id, initialId, initialCode), clock.GetUtcNow().UtcDateTime, false));
            await context.SaveChangesAsync();
            clock.Advance(TimeSpan.FromMinutes(1));
            await Task.WhenAll(
                UseService(Resend),
                UseService(Resend));
            var code = Assert.Single(sender.Codes);
            var verified = await Task.WhenAll(
                UseService(service => service.VerifyAsync(email, code, default)),
                UseService(service => service.VerifyAsync(email, code, default)));
            Assert.Single(verified, result => result);
            Assert.True(await context.Users.Where(account => account.Id == user.Id)
                .Select(account => account.IsEmailVerified).SingleAsync());
            var records = await context.EmailVerificationCodes.AsNoTracking()
                .Where(challenge => challenge.UserId == user.Id).ToListAsync();
            Assert.Equal(2, records.Count);
            Assert.Single(records, challenge => challenge.UsedAt is not null);
            Assert.Single(records, challenge => challenge.InvalidatedAt is not null);
            Assert.All(records, challenge => Assert.Equal(32, challenge.CodeHash.Length));
        }
        finally
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM Users WHERE Id = {user.Id}");
        }

        async Task<bool> Resend(EmailVerificationService service)
        {
            await service.IssueAsync(email, true, default);
            return true;
        }

        async Task<T> UseService<T>(Func<EmailVerificationService, Task<T>> operation)
        {
            await using var requestScope = provider.CreateAsyncScope();
            return await operation(requestScope.ServiceProvider.GetRequiredService<EmailVerificationService>());
        }
    }
}
