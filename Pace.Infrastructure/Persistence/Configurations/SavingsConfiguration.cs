using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Infrastructure.Persistence.Configurations;

public sealed class SavingsPlanConfiguration : IEntityTypeConfiguration<SavingsPlan>
{
    public void Configure(EntityTypeBuilder<SavingsPlan> builder)
    {
        builder.ToTable("SavingsPlans", table =>
        {
            var currencies = string.Join(", ", RegionalPreferences.SupportedCurrencies.Select(code => $"'{code}'"));
            table.HasCheckConstraint("CK_SavingsPlans_Type", "CAST(Type AS BINARY) IN ('target_based', 'general') AND (Type = 'general' OR TargetAmount IS NOT NULL)");
            table.HasCheckConstraint("CK_SavingsPlans_Frequency", "CAST(Frequency AS BINARY) IN ('daily', 'weekly', 'monthly', 'flexible')");
            table.HasCheckConstraint("CK_SavingsPlans_Currency", $"CAST(Currency AS BINARY) IN ({currencies})");
            table.HasCheckConstraint("CK_SavingsPlans_Money", "InitialSavedAmount >= 0 AND (TargetAmount IS NULL OR TargetAmount > 0) AND (ExpectedContributionAmount IS NULL OR ExpectedContributionAmount > 0)");
            table.HasCheckConstraint("CK_SavingsPlans_Dates", "(TargetDate IS NULL OR TargetDate >= StartDate) AND (CompletedOn IS NULL OR (CompletedOn >= StartDate AND TargetAmount IS NOT NULL))");
            table.HasCheckConstraint("CK_SavingsPlans_Name", "CHAR_LENGTH(TRIM(Name)) > 0");
            table.HasCheckConstraint("CK_SavingsPlans_Reminder", "TIME_TO_SEC(ReminderTime) BETWEEN 0 AND 86340 AND MOD(TIME_TO_SEC(ReminderTime), 60) = 0");
        });
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.HasAlternateKey(row => new { row.Id, row.UserId });
        builder.HasIndex(row => new { row.UserId, row.ClientSubmissionId }).IsUnique();
        builder.HasIndex(row => new { row.UserId, row.CreatedAt, row.Id });
        builder.HasIndex(row => new { row.UserId, row.Currency });
        builder.Property(row => row.SubmissionDigest).HasColumnType("binary(32)");
        builder.Property(row => row.Name).HasMaxLength(SavingsPlan.NameMaxLength);
        builder.Property(row => row.Type).HasMaxLength(12);
        builder.Property(row => row.Frequency).HasMaxLength(8);
        builder.Property(row => row.Currency).HasMaxLength(3);
        builder.Property(row => row.TargetAmount).HasPrecision(18, 2);
        builder.Property(row => row.ExpectedContributionAmount).HasPrecision(18, 2);
        builder.Property(row => row.InitialSavedAmount).HasPrecision(18, 2);
        builder.Property(row => row.StartDate).HasColumnType("date")
            .HasConversion(value => value.ToDateTime(TimeOnly.MinValue), value => DateOnly.FromDateTime(value));
        builder.Property(row => row.TargetDate).HasColumnType("date")
            .HasConversion(value => value!.Value.ToDateTime(TimeOnly.MinValue), value => DateOnly.FromDateTime(value));
        builder.Property(row => row.CompletedOn).HasColumnType("date")
            .HasConversion(value => value!.Value.ToDateTime(TimeOnly.MinValue), value => DateOnly.FromDateTime(value));
        builder.Property(row => row.ReminderTime).HasColumnType("time")
            .HasConversion(value => value.ToTimeSpan(), value => TimeOnly.FromTimeSpan(value));
        builder.Property(row => row.CreatedAt).HasPrecision(6);
        builder.HasOne<User>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SavingsContributionConfiguration : IEntityTypeConfiguration<SavingsContribution>
{
    public void Configure(EntityTypeBuilder<SavingsContribution> builder)
    {
        builder.ToTable("SavingsContributions", table => table.HasCheckConstraint("CK_SavingsContributions_Amount", "Amount > 0"));
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.HasIndex(row => new { row.UserId, row.ClientSubmissionId }).IsUnique();
        builder.HasIndex(row => new { row.PlanId, row.UserId, row.ContributionDate, row.CreatedAt, row.Id });
        builder.Property(row => row.SubmissionDigest).HasColumnType("binary(32)");
        builder.Property(row => row.Amount).HasPrecision(18, 2);
        builder.Property(row => row.ContributionDate).HasColumnType("date")
            .HasConversion(value => value.ToDateTime(TimeOnly.MinValue), value => DateOnly.FromDateTime(value));
        builder.Property(row => row.Notes).HasMaxLength(TransactionRules.NotesMaxLength);
        builder.Property(row => row.CreatedAt).HasPrecision(6);
        builder.HasOne<SavingsPlan>().WithMany().HasForeignKey(row => new { row.PlanId, row.UserId })
            .HasPrincipalKey(row => new { row.Id, row.UserId }).OnDelete(DeleteBehavior.Restrict);
    }
}
