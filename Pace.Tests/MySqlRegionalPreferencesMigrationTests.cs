using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.Data.MySqlClient;
using Pace.Infrastructure.Persistence;

namespace Pace.Tests;

public sealed class MySqlRegionalPreferencesMigrationTests
{
    [RegistrationMySqlFact]
    public async Task Forward_migration_backfills_existing_preferences_without_touching_prior_values()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");

        var scratch = $"pace_region_test_{Guid.NewGuid():N}";
        await using var administrator = new MySqlConnection(connection.ConnectionString);
        await administrator.OpenAsync();
        await using var create = new MySqlCommand($"CREATE DATABASE `{scratch}`", administrator);
        await create.ExecuteNonQueryAsync();
        try
        {
            connection.Database = scratch;
            connection.Pooling = false;
            await using var database = new PaceDbContext(new DbContextOptionsBuilder<PaceDbContext>()
                .UseMySQL(connection.ConnectionString).Options);
            var migrator = database.GetService<IMigrator>();
            await migrator.MigrateAsync("20261211122913_AddNotificationPreferences");

            var id = Guid.NewGuid();
            var created = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            var updated = created.AddHours(1);
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO Users (Id, FirstName, LastName, Email, NormalizedEmail, PasswordHash,
                    IsEmailVerified, IsActive, CreatedAt, UpdatedAt)
                VALUES ({id}, 'Migration', 'Fixture', 'migration@example.invalid', 'MIGRATION@EXAMPLE.INVALID',
                    'test-fixture-hash', TRUE, TRUE, {created}, {updated})
                """);
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO UserPreferences (UserId, Theme, CreatedAt, UpdatedAt,
                    NotificationsEnabled, OverdueReminderAlerts)
                VALUES ({id}, 'dark', {created}, {updated}, FALSE, FALSE)
                """);

            await migrator.MigrateAsync("20261211225639_AddCurrencyAndTimezonePreferences");

            var existing = await database.UserPreferences.AsNoTracking().SingleAsync();
            Assert.Equal(id, existing.UserId);
            Assert.Equal("NGN", existing.Currency);
            Assert.Equal("Africa/Lagos", existing.Timezone);
            Assert.Equal("dark", existing.Theme);
            Assert.False(existing.NotificationsEnabled);
            Assert.False(existing.OverdueReminderAlerts);
            Assert.Equal(created, existing.CreatedAt);
            Assert.Equal(updated, existing.UpdatedAt);
            Assert.True((await database.Users.AsNoTracking().SingleAsync()).IsEmailVerified);
            await Assert.ThrowsAsync<MySqlException>(() => database.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE UserPreferences SET Currency = {"ngn"} WHERE UserId = {id}"));
            await Assert.ThrowsAsync<MySqlException>(() => database.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE UserPreferences SET Timezone = {"+01:00"} WHERE UserId = {id}"));

            await migrator.MigrateAsync();
            Assert.Empty(await database.Database.GetPendingMigrationsAsync());
            var afterCategories = await database.UserPreferences.AsNoTracking().SingleAsync();
            Assert.Equal((id, "dark", "NGN", "Africa/Lagos", updated, false),
                (afterCategories.UserId, afterCategories.Theme, afterCategories.Currency,
                    afterCategories.Timezone, afterCategories.UpdatedAt, afterCategories.NotificationsEnabled));
            Assert.Equal(id, (await database.Users.AsNoTracking().SingleAsync()).Id);
            var seeded = await database.FinancialCategories.AsNoTracking().ToListAsync();
            Assert.Equal(27, seeded.Count);
            Assert.All(seeded, category => Assert.True(category.IsSystem && category.UserId is null));
            var duplicateId = Guid.NewGuid();
            var shared = seeded.First();
            var duplicate = await Assert.ThrowsAsync<MySqlException>(() => database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO FinancialCategories (Id, Name, NormalizedName, Type, Icon, Color,
                    IsSystem, IsArchived, CreatedAt, UpdatedAt)
                VALUES ({duplicateId}, {shared.Name}, {shared.NormalizedName}, {shared.Type},
                    {shared.Icon}, {shared.Color}, TRUE, FALSE, {created}, {updated})
                """));
            Assert.Equal(1062, duplicate.Number);
        }
        finally
        {
            await using var drop = new MySqlCommand($"DROP DATABASE `{scratch}`", administrator);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
