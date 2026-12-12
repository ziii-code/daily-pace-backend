using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence.Configurations;

internal sealed class FinancialCategoryConfiguration : IEntityTypeConfiguration<FinancialCategory>
{
    private static readonly (int Id, string Type, string Name, string Icon, string Color)[] SystemCategories =
    [
        (1, FinancialCategory.Expense, "Food & Dining", "utensils", "#9A3412"),
        (2, FinancialCategory.Expense, "Transportation", "bus", "#1E40AF"),
        (3, FinancialCategory.Expense, "Groceries", "shopping-basket", "#166534"),
        (4, FinancialCategory.Expense, "Fuel", "fuel", "#92400E"),
        (5, FinancialCategory.Expense, "Airtime & Data", "smartphone", "#155E75"),
        (6, FinancialCategory.Expense, "Housing & Rent", "house", "#5B21B6"),
        (7, FinancialCategory.Expense, "Utilities", "zap", "#854D0E"),
        (8, FinancialCategory.Expense, "Healthcare", "heart-pulse", "#9F1239"),
        (9, FinancialCategory.Expense, "Education", "graduation-cap", "#3730A3"),
        (10, FinancialCategory.Expense, "Shopping", "shopping-bag", "#9A3412"),
        (11, FinancialCategory.Expense, "Entertainment", "film", "#1E40AF"),
        (12, FinancialCategory.Expense, "Giving & Donations", "heart-handshake", "#166534"),
        (13, FinancialCategory.Expense, "Family & Support", "users", "#92400E"),
        (14, FinancialCategory.Expense, "Subscriptions", "repeat", "#155E75"),
        (15, FinancialCategory.Expense, "Travel", "plane", "#5B21B6"),
        (16, FinancialCategory.Expense, "Debt Repayment", "credit-card", "#854D0E"),
        (17, FinancialCategory.Expense, "Personal Care", "sparkles", "#9F1239"),
        (18, FinancialCategory.Expense, "Other Expenses", "ellipsis", "#3730A3"),
        (101, FinancialCategory.Income, "Salary", "briefcase", "#1E40AF"),
        (102, FinancialCategory.Income, "Business Income", "store", "#166534"),
        (103, FinancialCategory.Income, "Freelance", "laptop", "#92400E"),
        (104, FinancialCategory.Income, "Allowance", "wallet", "#155E75"),
        (105, FinancialCategory.Income, "Gifts", "gift", "#5B21B6"),
        (106, FinancialCategory.Income, "Investment Returns", "trending-up", "#854D0E"),
        (107, FinancialCategory.Income, "Bonus", "star", "#9F1239"),
        (108, FinancialCategory.Income, "Refunds", "undo-2", "#3730A3"),
        (109, FinancialCategory.Income, "Other Income", "coins", "#9A3412"),
    ];

    public void Configure(EntityTypeBuilder<FinancialCategory> builder)
    {
        builder.ToTable("FinancialCategories", table =>
        {
            table.HasCheckConstraint("CK_FinancialCategories_Ownership",
                "(IsSystem = 1 AND UserId IS NULL AND IsArchived = 0) OR " +
                "(IsSystem = 0 AND UserId IS NOT NULL AND UserId <> '00000000-0000-0000-0000-000000000000')");
            table.HasCheckConstraint("CK_FinancialCategories_Type", "CAST(Type AS BINARY) IN ('expense', 'income')");
            var groups = SystemCategories.GroupBy(category => category.Type).Select(group =>
                $"(Type = '{group.Key}' AND NormalizedName IN ({string.Join(", ", group.Select(item => $"'{FinancialCategory.NormalizeName(item.Name).Replace("'", "''")}'"))}))");
            table.HasCheckConstraint("CK_FinancialCategories_ReservedName", $"IsSystem = 1 OR NOT ({string.Join(" OR ", groups)})");
        });
        builder.HasKey(category => category.Id);
        builder.Property(category => category.Id).ValueGeneratedNever();
        builder.Property(category => category.Name).HasMaxLength(FinancialCategory.NameMaxLength).IsRequired();
        builder.Property(category => category.NormalizedName).HasMaxLength(120).UseCollation("utf8mb4_0900_bin").IsRequired();
        builder.Property(category => category.Type).HasMaxLength(7).IsRequired();
        builder.Property(category => category.Icon).HasMaxLength(32).IsRequired();
        builder.Property(category => category.Color).HasMaxLength(7).IsRequired();
        builder.Property(category => category.CreatedAt).HasPrecision(6);
        builder.Property(category => category.UpdatedAt).HasPrecision(6);
        builder.Property<string>("OwnerScope").HasColumnType("varchar(36)").HasMaxLength(36)
            .HasComputedColumnSql("COALESCE(UserId, '00000000-0000-0000-0000-000000000000')", stored: false);
        builder.HasIndex("OwnerScope", nameof(FinancialCategory.Type), nameof(FinancialCategory.NormalizedName))
            .HasDatabaseName("IX_FinancialCategories_Owner_Type_Name").IsUnique();
        builder.HasIndex(category => new { category.UserId, category.Type, category.IsArchived });
        builder.HasOne<User>().WithMany().HasForeignKey(category => category.UserId).OnDelete(DeleteBehavior.Restrict);
        var timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        builder.HasData(SystemCategories.Select(category => new
        {
            Id = Guid.Parse($"c47e1000-62b7-47a1-8c14-{category.Id:D12}"),
            category.Name, NormalizedName = FinancialCategory.NormalizeName(category.Name), category.Type,
            category.Icon, category.Color, IsSystem = true, IsArchived = false,
            CreatedAt = timestamp, UpdatedAt = timestamp
        }));
    }
}
