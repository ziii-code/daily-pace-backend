using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Pace.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFinancialCategories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FinancialCategories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: true),
                    Name = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    NormalizedName = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false, collation: "utf8mb4_0900_bin"),
                    Type = table.Column<string>(type: "varchar(7)", maxLength: 7, nullable: false),
                    Icon = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    Color = table.Column<string>(type: "varchar(7)", maxLength: 7, nullable: false),
                    IsSystem = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    IsArchived = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: false),
                    OwnerScope = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: true, computedColumnSql: "COALESCE(UserId, '00000000-0000-0000-0000-000000000000')", stored: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FinancialCategories", x => x.Id);
                    table.CheckConstraint("CK_FinancialCategories_Ownership", "(IsSystem = 1 AND UserId IS NULL AND IsArchived = 0) OR (IsSystem = 0 AND UserId IS NOT NULL AND UserId <> '00000000-0000-0000-0000-000000000000')");
                    table.CheckConstraint("CK_FinancialCategories_ReservedName", "IsSystem = 1 OR NOT ((Type = 'expense' AND NormalizedName IN ('FOOD & DINING', 'TRANSPORTATION', 'GROCERIES', 'FUEL', 'AIRTIME & DATA', 'HOUSING & RENT', 'UTILITIES', 'HEALTHCARE', 'EDUCATION', 'SHOPPING', 'ENTERTAINMENT', 'GIVING & DONATIONS', 'FAMILY & SUPPORT', 'SUBSCRIPTIONS', 'TRAVEL', 'DEBT REPAYMENT', 'PERSONAL CARE', 'OTHER EXPENSES')) OR (Type = 'income' AND NormalizedName IN ('SALARY', 'BUSINESS INCOME', 'FREELANCE', 'ALLOWANCE', 'GIFTS', 'INVESTMENT RETURNS', 'BONUS', 'REFUNDS', 'OTHER INCOME')))");
                    table.CheckConstraint("CK_FinancialCategories_Type", "CAST(Type AS BINARY) IN ('expense', 'income')");
                    table.ForeignKey(
                        name: "FK_FinancialCategories_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.Sql(
                "ALTER TABLE `FinancialCategories` MODIFY `NormalizedName` varchar(120) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NOT NULL;");

            migrationBuilder.InsertData(
                table: "FinancialCategories",
                columns: new[] { "Id", "Color", "CreatedAt", "Icon", "IsArchived", "IsSystem", "Name", "NormalizedName", "Type", "UpdatedAt", "UserId" },
                values: new object[,]
                {
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000001"), "#9A3412", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "utensils", false, true, "Food & Dining", "FOOD & DINING", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000002"), "#1E40AF", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "bus", false, true, "Transportation", "TRANSPORTATION", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000003"), "#166534", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "shopping-basket", false, true, "Groceries", "GROCERIES", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000004"), "#92400E", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "fuel", false, true, "Fuel", "FUEL", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000005"), "#155E75", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "smartphone", false, true, "Airtime & Data", "AIRTIME & DATA", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000006"), "#5B21B6", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "house", false, true, "Housing & Rent", "HOUSING & RENT", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000007"), "#854D0E", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "zap", false, true, "Utilities", "UTILITIES", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000008"), "#9F1239", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "heart-pulse", false, true, "Healthcare", "HEALTHCARE", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000009"), "#3730A3", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "graduation-cap", false, true, "Education", "EDUCATION", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000010"), "#9A3412", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "shopping-bag", false, true, "Shopping", "SHOPPING", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000011"), "#1E40AF", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "film", false, true, "Entertainment", "ENTERTAINMENT", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000012"), "#166534", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "heart-handshake", false, true, "Giving & Donations", "GIVING & DONATIONS", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000013"), "#92400E", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "users", false, true, "Family & Support", "FAMILY & SUPPORT", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000014"), "#155E75", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "repeat", false, true, "Subscriptions", "SUBSCRIPTIONS", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000015"), "#5B21B6", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "plane", false, true, "Travel", "TRAVEL", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000016"), "#854D0E", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "credit-card", false, true, "Debt Repayment", "DEBT REPAYMENT", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000017"), "#9F1239", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "sparkles", false, true, "Personal Care", "PERSONAL CARE", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000018"), "#3730A3", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "ellipsis", false, true, "Other Expenses", "OTHER EXPENSES", "expense", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000101"), "#1E40AF", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "briefcase", false, true, "Salary", "SALARY", "income", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000102"), "#166534", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "store", false, true, "Business Income", "BUSINESS INCOME", "income", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000103"), "#92400E", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "laptop", false, true, "Freelance", "FREELANCE", "income", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000104"), "#155E75", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "wallet", false, true, "Allowance", "ALLOWANCE", "income", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000105"), "#5B21B6", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "gift", false, true, "Gifts", "GIFTS", "income", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000106"), "#854D0E", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "trending-up", false, true, "Investment Returns", "INVESTMENT RETURNS", "income", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000107"), "#9F1239", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "star", false, true, "Bonus", "BONUS", "income", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000108"), "#3730A3", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "undo-2", false, true, "Refunds", "REFUNDS", "income", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null },
                    { new Guid("c47e1000-62b7-47a1-8c14-000000000109"), "#9A3412", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "coins", false, true, "Other Income", "OTHER INCOME", "income", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null }
                });

            migrationBuilder.CreateIndex(
                name: "IX_FinancialCategories_Owner_Type_Name",
                table: "FinancialCategories",
                columns: new[] { "OwnerScope", "Type", "NormalizedName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FinancialCategories_UserId_Type_IsArchived",
                table: "FinancialCategories",
                columns: new[] { "UserId", "Type", "IsArchived" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FinancialCategories");
        }
    }
}
