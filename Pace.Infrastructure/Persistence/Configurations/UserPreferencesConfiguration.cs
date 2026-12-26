using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Infrastructure.Persistence.Configurations;

public sealed class UserPreferencesConfiguration : IEntityTypeConfiguration<UserPreferences>
{
    public void Configure(EntityTypeBuilder<UserPreferences> builder)
    {
        builder.ToTable("UserPreferences", table =>
        {
            table.HasCheckConstraint("CK_UserPreferences_Theme",
                $"CAST(`Theme` AS BINARY) IN ('{UserPreferences.DefaultTheme}', '{UserPreferences.LightTheme}', '{UserPreferences.DarkTheme}')");
            var supportedCurrencies = string.Join(", ", RegionalPreferences.SupportedCurrencies.Select(code => $"'{code}'"));
            table.HasCheckConstraint("CK_UserPreferences_Currency", $"CAST(`Currency` AS BINARY) IN ({supportedCurrencies})");
            table.HasCheckConstraint("CK_UserPreferences_Timezone",
                "CHAR_LENGTH(TRIM(`Timezone`)) > 0 AND `Timezone` NOT LIKE '+%' AND `Timezone` NOT LIKE '-%'");
        });
        builder.HasKey(settings => settings.UserId);
        builder.Property(settings => settings.UserId).ValueGeneratedNever();
        builder.Property(settings => settings.Theme).HasMaxLength(6).IsRequired().HasDefaultValue(UserPreferences.DefaultTheme);
        builder.Property(settings => settings.Currency).HasMaxLength(3).IsRequired().HasDefaultValue(RegionalPreferences.DefaultCurrency);
        builder.Property(settings => settings.Timezone).HasMaxLength(RegionalPreferences.TimezoneMaxLength).IsRequired()
            .HasDefaultValue(RegionalPreferences.DefaultTimezone);
        builder.Property(settings => settings.CreatedAt).HasPrecision(6);
        builder.Property(settings => settings.UpdatedAt).HasPrecision(6);
        builder.Property(row => row.Schedule).HasColumnType("longtext").HasConversion(
            value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
            json => JsonSerializer.Deserialize<NotificationSchedule>(json, (JsonSerializerOptions?)null));
        builder.Property(settings => settings.NextFinancialCheckUtc).HasPrecision(6);
        builder.HasIndex(settings => new { settings.NotificationsEnabled, settings.NextFinancialCheckUtc });
        builder.Property(settings => settings.NotificationsEnabled).HasDefaultValue(true);
        builder.Property(settings => settings.DailySpendingReminder).HasDefaultValue(true);
        builder.Property(settings => settings.ApproachingLimitAlert).HasDefaultValue(true);
        builder.Property(settings => settings.OverspendingAlert).HasDefaultValue(true);
        builder.Property(settings => settings.RemainingBalanceReminder).HasDefaultValue(false);
        builder.Property(settings => settings.EndOfDaySummary).HasDefaultValue(true);
        builder.Property(settings => settings.WeeklySpendingReport).HasDefaultValue(true);
        builder.Property(settings => settings.SavingsGoalReminder).HasDefaultValue(true);
        builder.Property(settings => settings.SpendingStreakReminder).HasDefaultValue(true);
        builder.Property(settings => settings.PersonalRemindersEnabled).HasDefaultValue(true);
        builder.Property(settings => settings.UpcomingReminderAlerts).HasDefaultValue(true);
        builder.Property(settings => settings.OverdueReminderAlerts).HasDefaultValue(true);
        builder.HasOne<User>().WithOne().HasForeignKey<UserPreferences>(settings => settings.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
