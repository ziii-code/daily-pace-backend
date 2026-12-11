using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence.Configurations;

public sealed class UserPreferencesConfiguration : IEntityTypeConfiguration<UserPreferences>
{
    public void Configure(EntityTypeBuilder<UserPreferences> builder)
    {
        builder.ToTable("UserPreferences", table => table.HasCheckConstraint("CK_UserPreferences_Theme",
            $"CAST(`Theme` AS BINARY) IN ('{UserPreferences.DefaultTheme}', '{UserPreferences.LightTheme}', '{UserPreferences.DarkTheme}')"));
        builder.HasKey(settings => settings.UserId);
        builder.Property(settings => settings.UserId).ValueGeneratedNever();
        builder.Property(settings => settings.Theme).HasMaxLength(6).IsRequired().HasDefaultValue(UserPreferences.DefaultTheme);
        builder.Property(settings => settings.CreatedAt).HasPrecision(6);
        builder.Property(settings => settings.UpdatedAt).HasPrecision(6);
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
