using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Infrastructure.Persistence.Configurations;

public sealed class ExpenseConfiguration : IEntityTypeConfiguration<Expense>
{
    public void Configure(EntityTypeBuilder<Expense> builder)
    {
        builder.ToTable("Expenses", table =>
        {
            table.HasCheckConstraint("CK_Expenses_Amount", "Amount > 0");
            table.HasCheckConstraint("CK_Expenses_Currency", ExactValues("Currency", RegionalPreferences.SupportedCurrencies));
            table.HasCheckConstraint("CK_Expenses_PaymentMethod", ExactValues("PaymentMethod", Expense.PaymentMethods));
            table.HasCheckConstraint("CK_Expenses_DeletionTimestamp",
                "DeletedAt IS NULL OR (DeletedAt = UpdatedAt AND DeletedAt >= CreatedAt)");
        });
        builder.HasKey(expense => expense.Id);
        builder.Property(expense => expense.Id).ValueGeneratedNever();
        builder.Property(expense => expense.Amount).HasPrecision(18, 2);
        builder.Property(expense => expense.Currency).HasMaxLength(3).IsRequired();
        builder.Property(expense => expense.PaymentMethod).HasMaxLength(20).IsRequired();
        builder.Property(expense => expense.SubmissionDigest).HasColumnType("binary(32)").IsRequired();
        builder.Property(expense => expense.ExpenseDate).HasColumnType("date")
            .HasConversion(date => date.ToDateTime(TimeOnly.MinValue), value => DateOnly.FromDateTime(value));
        builder.Property(expense => expense.Description).HasMaxLength(Expense.DescriptionMaxLength);
        builder.Property(expense => expense.Notes).HasMaxLength(Expense.NotesMaxLength);
        builder.Property(expense => expense.CreatedAt).HasPrecision(6);
        builder.Property(expense => expense.UpdatedAt).HasPrecision(6);
        builder.Property(expense => expense.DeletedAt).HasPrecision(6);

        builder.HasIndex(expense => new { expense.UserId, expense.ClientSubmissionId }).IsUnique();
        builder.HasIndex(expense => new { expense.UserId, expense.DeletedAt, expense.ExpenseDate, expense.CreatedAt, expense.Id });
        builder.HasOne<User>().WithMany().HasForeignKey(expense => expense.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FinancialCategory>().WithMany().HasForeignKey(expense => expense.CategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Income>().WithMany()
            .HasForeignKey(expense => new { expense.IncomeSourceId, expense.UserId, expense.Currency })
            .HasPrincipalKey(income => new { income.Id, income.UserId, income.Currency })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(expense => new { expense.IncomeSourceId, expense.UserId, expense.DeletedAt, expense.ExpenseDate });
        builder.ToTable("Expenses", table => table.HasCheckConstraint("CK_Expenses_Funding",
            "(IncomeSourceId IS NOT NULL) + (OpeningFundsId IS NOT NULL) + (BudgetId IS NOT NULL) <= 1"));
        builder.HasOne<OpeningFunds>().WithMany().HasForeignKey(row => new { row.OpeningFundsId, row.UserId, row.Currency })
            .HasPrincipalKey(row => new { row.Id, row.UserId, row.Currency }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<MonthlyBudget>().WithMany().HasForeignKey(row => new { row.BudgetId, row.UserId, row.Currency })
            .HasPrincipalKey(row => new { row.Id, row.UserId, row.Currency }).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(row => new { row.BudgetId, row.DeletedAt, row.ExpenseDate });
    }

    private static string ExactValues(string column, IEnumerable<string> values) =>
        $"CAST({column} AS BINARY) IN ({string.Join(", ", values.Select(value => $"'{value}'"))})";
}
