using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Infrastructure.Persistence.Configurations;

public sealed class MonthlyBudgetConfiguration : IEntityTypeConfiguration<MonthlyBudget>
{
    public void Configure(EntityTypeBuilder<MonthlyBudget> builder)
    {
        builder.ToTable("MonthlyBudgets", table =>
        {
            var codes = string.Join(", ", RegionalPreferences.SupportedCurrencies.Select(code => $"'{code}'"));
            table.HasCheckConstraint("CK_MonthlyBudgets_Amount", "SubmissionAmount > 0");
            table.HasCheckConstraint("CK_MonthlyBudgets_Currency", $"CAST(Currency AS BINARY) IN ({codes})");
            table.HasCheckConstraint("CK_MonthlyBudgets_Month", "DAYOFMONTH(Month) = 1");
            table.HasCheckConstraint("CK_MonthlyBudgets_Funding",
                "(IncomeSourceId IS NULL OR OpeningFundsId IS NULL) AND ((IncomeSourceId IS NULL AND OpeningFundsId IS NULL AND Name IS NULL) OR (Name IS NOT NULL AND CHAR_LENGTH(TRIM(Name)) > 0 AND (IncomeSourceId IS NOT NULL OR OpeningFundsId IS NOT NULL)))");
        });
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.Month).HasColumnType("date")
            .HasConversion(value => value.ToDateTime(TimeOnly.MinValue), value => DateOnly.FromDateTime(value));
        builder.Property(row => row.ArchivedOn).HasColumnType("date")
            .HasConversion(value => value!.Value.ToDateTime(TimeOnly.MinValue), value => DateOnly.FromDateTime(value));
        builder.Property(row => row.Currency).HasMaxLength(3).IsRequired();
        builder.Property(row => row.Name).HasMaxLength(100);
        builder.Ignore(row => row.IsFunded);
        builder.HasAlternateKey(row => new { row.Id, row.UserId, row.Currency });
        builder.HasOne<Income>().WithMany().HasForeignKey(row => new { row.IncomeSourceId, row.UserId, row.Currency })
            .HasPrincipalKey(row => new { row.Id, row.UserId, row.Currency }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OpeningFunds>().WithMany().HasForeignKey(row => new { row.OpeningFundsId, row.UserId, row.Currency })
            .HasPrincipalKey(row => new { row.Id, row.UserId, row.Currency }).OnDelete(DeleteBehavior.Restrict);
        builder.Property(row => row.SubmissionAmount).HasPrecision(18, 2);
        builder.Property(row => row.CreatedAt).HasPrecision(6);
        builder.Property(row => row.UpdatedAt).HasPrecision(6);
        builder.Property<int?>("ActiveSlot").HasComputedColumnSql("CASE WHEN ArchivedOn IS NULL THEN 1 ELSE NULL END", stored: false);
        builder.HasIndex(row => new { row.UserId, row.ClientSubmissionId }).IsUnique();
        builder.HasIndex("UserId", "Month", "Currency", "ActiveSlot").IsUnique();
        builder.HasOne<User>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SpendingPlanRevisionConfiguration : IEntityTypeConfiguration<SpendingPlanRevision>
{
    public void Configure(EntityTypeBuilder<SpendingPlanRevision> builder)
    {
        builder.ToTable("SpendingPlanRevisions", table =>
        {
            var codes = string.Join(", ", RegionalPreferences.SupportedCurrencies.Select(code => $"'{code}'"));
            table.HasCheckConstraint("CK_PlanRevisions_Currency", $"Currency IS NULL OR CAST(Currency AS BINARY) IN ({codes})");
            table.HasCheckConstraint("CK_PlanRevisions_Spending", "SpentAtChange >= 0");
            table.HasCheckConstraint("CK_PlanRevisions_Kind", """
                (BudgetId IS NOT NULL AND Mode IS NULL AND Currency IS NOT NULL AND Amount IS NOT NULL AND Amount > 0 AND RolloverEnabled = 0)
                OR (BudgetId IS NULL AND Mode IS NOT NULL AND (
                    (CAST(Mode AS BINARY) = 'none' AND Currency IS NULL AND Amount IS NULL AND RolloverEnabled = 0)
                    OR (CAST(Mode AS BINARY) = 'manual' AND Currency IS NOT NULL AND Amount IS NOT NULL AND Amount > 0)
                    OR (CAST(Mode AS BINARY) = 'automatic' AND Currency IS NOT NULL AND Amount IS NULL)))
                """);
        });
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedOnAdd();
        builder.Property(row => row.EffectiveOn).HasColumnType("date")
            .HasConversion(value => value.ToDateTime(TimeOnly.MinValue), value => DateOnly.FromDateTime(value));
        builder.Property(row => row.MonthAtChange).HasColumnType("date")
            .HasConversion(value => value.ToDateTime(TimeOnly.MinValue), value => DateOnly.FromDateTime(value));
        builder.Property(row => row.Currency).HasMaxLength(3);
        builder.Property(row => row.Mode).HasMaxLength(9);
        builder.Property(row => row.Amount).HasPrecision(18, 2);
        builder.Property(row => row.SpentAtChange).HasPrecision(28, 2);
        builder.HasIndex(row => new { row.UserId, row.BudgetId, row.EffectiveOn, row.Id });
        builder.HasOne<User>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<MonthlyBudget>().WithMany().HasForeignKey(row => new { row.BudgetId, row.UserId })
            .HasPrincipalKey(row => new { row.Id, row.UserId }).OnDelete(DeleteBehavior.Restrict);
    }
}
