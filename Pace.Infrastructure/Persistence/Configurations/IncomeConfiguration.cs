using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Infrastructure.Persistence.Configurations;

public sealed class IncomeConfiguration : IEntityTypeConfiguration<Income>
{
    public void Configure(EntityTypeBuilder<Income> builder)
    {
        builder.ToTable("Incomes", table =>
        {
            table.HasCheckConstraint("CK_Incomes_Amount", "Amount > 0");
            table.HasCheckConstraint("CK_Incomes_Currency", ExactValues("Currency", RegionalPreferences.SupportedCurrencies));
            table.HasCheckConstraint("CK_Incomes_PaymentMethod", ExactValues("PaymentMethod", TransactionRules.PaymentMethods));
            table.HasCheckConstraint("CK_Incomes_DeletionTimestamp",
                "DeletedAt IS NULL OR (DeletedAt = UpdatedAt AND DeletedAt >= CreatedAt)");
        });
        builder.HasKey(income => income.Id);
        builder.Property(income => income.Id).ValueGeneratedNever();
        builder.Property(income => income.Amount).HasPrecision(18, 2);
        builder.Property(income => income.Currency).HasMaxLength(3).IsRequired();
        builder.Property(income => income.PaymentMethod).HasMaxLength(20).IsRequired();
        builder.Property(income => income.SubmissionDigest).HasColumnType("binary(32)").IsRequired();
        builder.Property(income => income.IncomeDate).HasColumnType("date")
            .HasConversion(date => date.ToDateTime(TimeOnly.MinValue), value => DateOnly.FromDateTime(value));
        builder.Property(income => income.Description).HasMaxLength(TransactionRules.DescriptionMaxLength);
        builder.Property(income => income.Notes).HasMaxLength(TransactionRules.NotesMaxLength);
        builder.Property(income => income.SourceName).HasMaxLength(100);
        builder.Property(income => income.CreatedAt).HasPrecision(6);
        builder.Property(income => income.UpdatedAt).HasPrecision(6);
        builder.Property(income => income.DeletedAt).HasPrecision(6);

        builder.HasIndex(income => new { income.UserId, income.ClientSubmissionId }).IsUnique();
        builder.HasIndex(income => new { income.UserId, income.DeletedAt, income.IncomeDate, income.CreatedAt, income.Id });
        builder.HasOne<User>().WithMany().HasForeignKey(income => income.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FinancialCategory>().WithMany().HasForeignKey(income => income.CategoryId).OnDelete(DeleteBehavior.Restrict);
    }

    private static string ExactValues(string column, IEnumerable<string> values) =>
        $"CAST({column} AS BINARY) IN ({string.Join(", ", values.Select(value => $"'{value}'"))})";
}
