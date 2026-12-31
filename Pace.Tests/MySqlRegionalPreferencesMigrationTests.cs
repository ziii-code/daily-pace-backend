using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.Data.MySqlClient;
using Pace.Domain.Entities;
using Pace.Infrastructure.Persistence;

namespace Pace.Tests;

public sealed class MySqlRegionalPreferencesMigrationTests
{
    private const string counters = "20261231130309_PersistentCredentialCounters";
    private const string outbox = "20261231125026_DurableEmailDelivery";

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

            // Query only columns available at these historical migration targets.
            var historicalPreferences = database.UserPreferences.Select(p => new
            {
                p.UserId, p.Currency, p.Timezone, p.Theme, p.NotificationsEnabled,
                p.OverdueReminderAlerts, p.CreatedAt, p.UpdatedAt
            });
            var existing = await historicalPreferences.SingleAsync();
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

            await migrator.MigrateAsync("20261211233949_AddFinancialCategories");
            var afterCategories = await historicalPreferences.SingleAsync();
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

            Assert.Collection(await database.Database.GetPendingMigrationsAsync(),
                migration => Assert.Equal("20261212072105_AddExpenses", migration),
                migration => Assert.Equal("20261212073632_EnforceExpenseDeletionConsistency", migration),
                migration => Assert.Equal("20261212204239_AddIncomes", migration),
                migration => Assert.Equal("20261213122622_AddIncomeSources", migration),
                migration => Assert.Equal("20261213130946_AddSpendingPlans", migration),
                migration => Assert.Equal("20261213174523_AddFinancialActivity", migration),
                migration => Assert.Equal("20261214225428_AddBrowserSessionCredential", migration),
                migration => Assert.Equal("20261216135901_AddFundedBudgets", migration),
                migration => Assert.Equal("20261216154121_AddSavingsManagement", migration),
                migration => Assert.Equal("20261226160000_ScheduleFinancialChecks", migration),
                migration => Assert.Equal("20261226170000_AddScheduledNotifications", migration),
                migration => Assert.Equal("20261226180000_PersonalRemindersAndWebPush", migration),
                migration => Assert.Equal(outbox, migration),
                migration => Assert.Equal(counters, migration));
            await migrator.MigrateAsync("20261212073632_EnforceExpenseDeletionConsistency");
            Assert.Equal(new[] { "20261212204239_AddIncomes", "20261213122622_AddIncomeSources", "20261213130946_AddSpendingPlans", "20261213174523_AddFinancialActivity", "20261214225428_AddBrowserSessionCredential", "20261216135901_AddFundedBudgets", "20261216154121_AddSavingsManagement", "20261226160000_ScheduleFinancialChecks", "20261226170000_AddScheduledNotifications", "20261226180000_PersonalRemindersAndWebPush", outbox, counters },
                await database.Database.GetPendingMigrationsAsync());
            await migrator.MigrateAsync("20261213174523_AddFinancialActivity");
            var existingSession = Guid.NewGuid();
            var expiry = created.AddDays(30);
            await database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO UserSessions (Id, UserId, CreatedAt, ExpiresAt, LastActivityAt)
                VALUES ({existingSession}, {id}, {created}, {expiry}, {created})
                """);
            // Exercise each Batch 7 boundary independently on a populated pre-Batch-7 schema.
            const string before = "20261216154121_AddSavingsManagement";
            const string checks = "20261226160000_ScheduleFinancialChecks";
            const string scheduled = "20261226170000_AddScheduledNotifications";
            const string push = "20261226180000_PersonalRemindersAndWebPush";
            await migrator.MigrateAsync(before);
            Assert.Equal(new[] { checks, scheduled, push, outbox, counters }, await database.Database.GetPendingMigrationsAsync());
            await migrator.MigrateAsync(checks);
            Assert.Null(await database.UserPreferences.Select(p => p.NextFinancialCheckUtc).SingleAsync());
            await migrator.MigrateAsync(scheduled);
            Assert.Null(await database.UserPreferences.Select(p => p.Schedule).SingleAsync());
            Assert.Empty(await database.FinancialNotifications.Select(n => new { n.Summary, n.SavingsPlanId }).ToListAsync());
            await migrator.MigrateAsync(push);
            Assert.Empty(await database.PersonalReminders.ToListAsync());
            Assert.Empty(await database.PushDevices.ToListAsync());
            Assert.Empty(await database.PushDeliveries.ToListAsync());
            Assert.Empty(await database.FinancialNotifications.Select(n => n.ReminderId).ToListAsync());
            await migrator.MigrateAsync(before);
            Assert.Equal(new[] { checks, scheduled, push, outbox, counters }, await database.Database.GetPendingMigrationsAsync());
            await migrator.MigrateAsync();
            Assert.Null((await database.UserSessions.AsNoTracking().SingleAsync(row => row.Id == existingSession)).BrowserCredentialHash);
            var browserDigest = new byte[32];
            database.UserSessions.Add(new(id, created, browserDigest));
            await database.SaveChangesAsync();
            Assert.Equal(1062, (await Assert.ThrowsAsync<MySqlException>(() => database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO UserSessions (Id, UserId, CreatedAt, ExpiresAt, LastActivityAt, BrowserCredentialHash)
                VALUES ({Guid.NewGuid()}, {id}, {created}, {expiry}, {created}, {browserDigest})
                """))).Number);
            await migrator.MigrateAsync("20261213174523_AddFinancialActivity");
            Assert.Equal(1L, Assert.Single(await database.Database.SqlQuery<long>($"""
                SELECT COUNT(*) AS Value FROM UserSessions WHERE Id = {existingSession}
                """).ToListAsync()));
            await migrator.MigrateAsync();
            Assert.Empty(await database.Database.GetPendingMigrationsAsync());
            Assert.Empty(await database.Expenses.AsNoTracking().ToListAsync());
            Assert.Equal(27, await database.FinancialCategories.CountAsync());
            Assert.Equal(existing.UpdatedAt, (await database.UserPreferences.AsNoTracking().SingleAsync()).UpdatedAt);
            var expenseCategory = seeded.First(category => category.Type == FinancialCategory.Expense);
            var submission = Guid.NewGuid();
            var expenseId = Guid.NewGuid();
            var expenseDate = new DateTime(2026, 1, 1);
            await InsertExpense(expenseId, 15.25m, "USD", "card");
            var expense = await database.Expenses.AsNoTracking().SingleAsync();
            Assert.Equal((expenseId, id, submission, 15.25m, "USD", new DateOnly(2026, 1, 1)),
                (expense.Id, expense.UserId, expense.ClientSubmissionId, expense.Amount, expense.Currency, expense.ExpenseDate));
            Assert.Equal(1062, (await Assert.ThrowsAsync<MySqlException>(() =>
                InsertExpense(Guid.NewGuid(), 15.25m, "USD", "card"))).Number);
            foreach (var values in new[] { (0m, "USD", "card"), (1m, "usd", "card"), (1m, "USD", "CARD") })
                Assert.Equal(3819, (await Assert.ThrowsAsync<MySqlException>(() =>
                    InsertExpense(Guid.NewGuid(), values.Item1, values.Item2, values.Item3))).Number);
            Assert.Equal(3819, (await Assert.ThrowsAsync<MySqlException>(() =>
                database.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE Expenses SET DeletedAt = {created} WHERE Id = {expenseId}
                    """))).Number);
            Assert.Equal(1, await database.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE Expenses SET DeletedAt = {updated} WHERE Id = {expenseId}
                """));

            Assert.Empty(await database.Incomes.AsNoTracking().ToListAsync());
            var incomeCategory = seeded.First(category => category.Type == FinancialCategory.Income).Id;
            var incomeId = Guid.NewGuid();
            await using (var mysql = new MySqlConnection(connection.ConnectionString))
            {
                await mysql.OpenAsync();
                await using var command = new MySqlCommand("SHOW CREATE TABLE Incomes", mysql);
                await using var reader = await command.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                var ddl = reader.GetString(1);
                Assert.Contains("`Amount` decimal(18,2)", ddl, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("`IncomeDate` date", ddl, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("UNIQUE KEY `IX_Incomes_UserId_ClientSubmissionId` (`UserId`,`ClientSubmissionId`)", ddl);
                Assert.Contains("KEY `IX_Incomes_UserId_DeletedAt_IncomeDate_CreatedAt_Id` (`UserId`,`DeletedAt`,`IncomeDate`,`CreatedAt`,`Id`)", ddl);
                Assert.Contains("FOREIGN KEY (`UserId`) REFERENCES `Users` (`Id`)", ddl, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("FOREIGN KEY (`CategoryId`) REFERENCES `FinancialCategories` (`Id`)", ddl, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("CK_Incomes_DeletionTimestamp", ddl);
            }
            var restrictiveForeignKeys = await database.Database.SqlQueryRaw<int>("""
                SELECT COUNT(*) AS Value FROM information_schema.REFERENTIAL_CONSTRAINTS
                WHERE CONSTRAINT_SCHEMA = DATABASE() AND LOWER(TABLE_NAME) = 'incomes'
                    AND DELETE_RULE IN ('RESTRICT', 'NO ACTION')
                """).ToListAsync();
            Assert.Equal(2, Assert.Single(restrictiveForeignKeys));
            await InsertIncome(incomeId, id, incomeCategory, 9999999999999999.99m, "USD", "card");
            Assert.Equal(9999999999999999.99m, (await database.Incomes.AsNoTracking().SingleAsync()).Amount);
            Assert.Equal(1062, (await Assert.ThrowsAsync<MySqlException>(() =>
                InsertIncome(Guid.NewGuid(), id, incomeCategory, 1m, "USD", "card"))).Number);
            foreach (var values in new[] { (0m, "USD", "card"), (1m, "usd", "card"), (1m, "USD", "CARD") })
                Assert.Equal(3819, (await Assert.ThrowsAsync<MySqlException>(() =>
                    InsertIncome(Guid.NewGuid(), id, incomeCategory, values.Item1, values.Item2, values.Item3))).Number);
            Assert.Equal(1452, (await Assert.ThrowsAsync<MySqlException>(() =>
                InsertIncome(Guid.NewGuid(), Guid.NewGuid(), incomeCategory, 1m, "USD", "card", Guid.NewGuid()))).Number);
            Assert.Equal(1452, (await Assert.ThrowsAsync<MySqlException>(() =>
                InsertIncome(Guid.NewGuid(), id, Guid.NewGuid(), 1m, "USD", "card", Guid.NewGuid()))).Number);
            Assert.Equal(3819, (await Assert.ThrowsAsync<MySqlException>(() =>
                database.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE Incomes SET DeletedAt = {created} WHERE Id = {incomeId}
                    """))).Number);
            Assert.Equal(1, await database.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE Expenses SET IncomeSourceId = {incomeId} WHERE Id = {expenseId}
                """));
            Assert.Equal(1452, (await Assert.ThrowsAsync<MySqlException>(() =>
                database.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE Expenses SET Currency = 'NGN' WHERE Id = {expenseId}
                    """))).Number);
            Assert.Equal(incomeId, (await database.Expenses.AsNoTracking().SingleAsync()).IncomeSourceId);
            Assert.Empty(await database.MonthlyBudgets.AsNoTracking().ToListAsync());
            Assert.Empty(await database.SpendingPlanRevisions.AsNoTracking().ToListAsync());
            await using (var mysql = new MySqlConnection(connection.ConnectionString))
            {
                await mysql.OpenAsync();
                await using var command = new MySqlCommand("SHOW CREATE TABLE MonthlyBudgets", mysql);
                await using var reader = await command.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                var ddl = reader.GetString(1);
                Assert.Contains("`SubmissionAmount` decimal(18,2)", ddl, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("VIRTUAL", ddl, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("IX_MonthlyBudgets_UserId_Month_Currency_ActiveSlot", ddl);
            }
            var planMonth = new DateOnly(2026, 1, 1);
            var budget = new MonthlyBudget(id, Guid.NewGuid(), planMonth, "USD", 100m, created);
            database.MonthlyBudgets.Add(budget);
            database.SpendingPlanRevisions.Add(SpendingPlanRevision.Budget(budget, planMonth, 100m, 0m));
            await database.SaveChangesAsync();
            Assert.Equal(1062, (await Assert.ThrowsAsync<MySqlException>(() =>
                database.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO MonthlyBudgets (Id, UserId, ClientSubmissionId, Month, Currency, SubmissionAmount, CreatedAt, UpdatedAt)
                    VALUES ({Guid.NewGuid()}, {id}, {Guid.NewGuid()}, {expenseDate}, 'USD', 50, {created}, {updated})
                    """))).Number);
            Assert.Equal(3819, (await Assert.ThrowsAsync<MySqlException>(() =>
                database.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE SpendingPlanRevisions SET SpentAtChange = -1 WHERE BudgetId = {budget.Id}
                    """))).Number);
            database.NoSpendDays.Add(new(id, planMonth, created));
            database.FinancialNotifications.Add(new(Guid.NewGuid(), id, "daily_approaching", "fixture", planMonth,
                "USD", null, created));
            await database.SaveChangesAsync();
            Assert.Equal(1062, (await Assert.ThrowsAsync<MySqlException>(() =>
                database.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO NoSpendDays (UserId, Date, ConfirmedAt) VALUES ({id}, {expenseDate}, {created})
                    """))).Number);
            Assert.Equal(1062, (await Assert.ThrowsAsync<MySqlException>(() =>
                database.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO FinancialNotifications (Id, UserId, Kind, EventKey, PeriodDate, CreatedAt)
                    VALUES ({Guid.NewGuid()}, {id}, 'daily_approaching', 'fixture', {expenseDate}, {created})
                    """))).Number);
            await migrator.MigrateAsync("20261216135901_AddFundedBudgets");
            Assert.Equal(1146, (await Assert.ThrowsAsync<MySqlException>(() => database.SavingsPlans.CountAsync())).Number);
            await migrator.MigrateAsync();
            var savingsPlan = new SavingsPlan(id, Guid.NewGuid(), new byte[32], SavingsPlan.TargetBased, "Fixture savings",
                "USD", 100, null, null, planMonth, SavingsPlan.Monthly, 0, new TimeOnly(19, 0), created);
            database.SavingsPlans.Add(savingsPlan);
            database.SavingsContributions.Add(new(savingsPlan, Guid.NewGuid(), new byte[32], 15, planMonth, null, created));
            await database.SaveChangesAsync();
            Assert.Equal(3819, (await Assert.ThrowsAsync<MySqlException>(() =>
                database.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE SavingsPlans SET TargetAmount = NULL WHERE Id = {savingsPlan.Id}
                    """))).Number);
            Assert.Equal(1452, (await Assert.ThrowsAsync<MySqlException>(() =>
                database.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE SavingsContributions SET UserId = {Guid.NewGuid()} WHERE PlanId = {savingsPlan.Id}
                    """))).Number);
            var savingsRestrictions = await database.Database.SqlQueryRaw<int>("""
                SELECT COUNT(*) AS Value FROM information_schema.REFERENTIAL_CONSTRAINTS
                WHERE CONSTRAINT_SCHEMA = DATABASE() AND TABLE_NAME IN ('SavingsPlans', 'SavingsContributions')
                    AND DELETE_RULE IN ('RESTRICT', 'NO ACTION')
                """).ToListAsync();
            Assert.Equal(2, Assert.Single(savingsRestrictions));
            await migrator.MigrateAsync("20261216135901_AddFundedBudgets");
            Assert.Equal(incomeId, await database.Expenses.Select(row => row.IncomeSourceId).SingleAsync());
            Assert.Equal(budget.Id, await database.MonthlyBudgets.Select(row => row.Id).SingleAsync());
            await migrator.MigrateAsync();
            Assert.Empty(await database.SavingsPlans.AsNoTracking().ToListAsync());
            await migrator.MigrateAsync("20261213130946_AddSpendingPlans");
            Assert.Equal(1146, (await Assert.ThrowsAsync<MySqlException>(() => database.NoSpendDays.CountAsync())).Number);
            Assert.Equal(1146, (await Assert.ThrowsAsync<MySqlException>(() => database.FinancialNotifications.CountAsync())).Number);
            Assert.Equal(budget.Id, await database.MonthlyBudgets.Select(row => row.Id).SingleAsync());
            await migrator.MigrateAsync("20261213122622_AddIncomeSources");
            Assert.Equal(new[] { "20261213130946_AddSpendingPlans", "20261213174523_AddFinancialActivity", "20261214225428_AddBrowserSessionCredential", "20261216135901_AddFundedBudgets", "20261216154121_AddSavingsManagement", "20261226160000_ScheduleFinancialChecks", "20261226170000_AddScheduledNotifications", "20261226180000_PersonalRemindersAndWebPush", outbox, counters },
                await database.Database.GetPendingMigrationsAsync());
            Assert.Equal(1146, (await Assert.ThrowsAsync<MySqlException>(() => database.MonthlyBudgets.CountAsync())).Number);
            Assert.Equal(incomeId, await database.Expenses.Select(row => row.IncomeSourceId).SingleAsync());
            await migrator.MigrateAsync("20261212073632_EnforceExpenseDeletionConsistency");
            Assert.Equal(new[] { "20261212204239_AddIncomes", "20261213122622_AddIncomeSources", "20261213130946_AddSpendingPlans", "20261213174523_AddFinancialActivity", "20261214225428_AddBrowserSessionCredential", "20261216135901_AddFundedBudgets", "20261216154121_AddSavingsManagement", "20261226160000_ScheduleFinancialChecks", "20261226170000_AddScheduledNotifications", "20261226180000_PersonalRemindersAndWebPush", outbox, counters },
                await database.Database.GetPendingMigrationsAsync());
            Assert.Equal(1146, (await Assert.ThrowsAsync<MySqlException>(() => database.Incomes.CountAsync())).Number);
            Assert.Equal(1L, Assert.Single(await database.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM Expenses").ToListAsync()));
            Assert.Equal(id, (await database.Users.AsNoTracking().SingleAsync()).Id);
            Assert.Equal(27, await database.FinancialCategories.CountAsync());
            await migrator.MigrateAsync();
            Assert.Empty(await database.Incomes.AsNoTracking().ToListAsync());

            Task<int> InsertIncome(Guid recordId, Guid ownerId, Guid categoryId, decimal amount, string currency,
                string method, Guid? submissionId = null) =>
                database.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO Incomes (Id, UserId, ClientSubmissionId, SubmissionDigest, CategoryId,
                        Amount, Currency, IncomeDate, PaymentMethod, CreatedAt, UpdatedAt)
                    VALUES ({recordId}, {ownerId}, {submissionId ?? submission}, {new byte[32]}, {categoryId},
                        {amount}, {currency}, {expenseDate}, {method}, {created}, {updated})
                    """);

            Task<int> InsertExpense(Guid recordId, decimal amount, string currency, string method) =>
                database.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO Expenses (Id, UserId, ClientSubmissionId, SubmissionDigest, CategoryId,
                        Amount, Currency, ExpenseDate, PaymentMethod, CreatedAt, UpdatedAt)
                    VALUES ({recordId}, {id}, {submission}, {new byte[32]}, {expenseCategory.Id},
                        {amount}, {currency}, {expenseDate}, {method}, {created}, {updated})
                    """);
        }
        finally
        {
            await using var drop = new MySqlCommand($"DROP DATABASE `{scratch}`", administrator);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
