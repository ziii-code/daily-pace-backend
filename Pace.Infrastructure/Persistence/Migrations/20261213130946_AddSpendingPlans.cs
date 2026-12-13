using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace Pace.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSpendingPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MonthlyBudgets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false),
                    ClientSubmissionId = table.Column<Guid>(type: "char(36)", nullable: false),
                    Month = table.Column<DateTime>(type: "date", nullable: false),
                    Currency = table.Column<string>(type: "varchar(3)", maxLength: 3, nullable: false),
                    SubmissionAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ArchivedOn = table.Column<DateTime>(type: "date", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: false),
                    ActiveSlot = table.Column<int>(type: "int", nullable: true, computedColumnSql: "CASE WHEN ArchivedOn IS NULL THEN 1 ELSE NULL END", stored: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MonthlyBudgets", x => x.Id);
                    table.UniqueConstraint("AK_MonthlyBudgets_Id_UserId", x => new { x.Id, x.UserId });
                    table.CheckConstraint("CK_MonthlyBudgets_Amount", "SubmissionAmount > 0");
                    table.CheckConstraint("CK_MonthlyBudgets_Currency", "CAST(Currency AS BINARY) IN ('NGN', 'USD', 'GBP', 'EUR', 'GHS', 'CAD', 'ZAR')");
                    table.CheckConstraint("CK_MonthlyBudgets_Month", "DAYOFMONTH(Month) = 1");
                    table.ForeignKey(
                        name: "FK_MonthlyBudgets_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "SpendingPlanRevisions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false),
                    BudgetId = table.Column<Guid>(type: "char(36)", nullable: true),
                    EffectiveOn = table.Column<DateTime>(type: "date", nullable: false),
                    MonthAtChange = table.Column<DateTime>(type: "date", nullable: false),
                    Mode = table.Column<string>(type: "varchar(9)", maxLength: 9, nullable: true),
                    Currency = table.Column<string>(type: "varchar(3)", maxLength: 3, nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    RolloverEnabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    SpentAtChange = table.Column<decimal>(type: "decimal(28,2)", precision: 28, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpendingPlanRevisions", x => x.Id);
                    table.CheckConstraint("CK_PlanRevisions_Currency", "Currency IS NULL OR CAST(Currency AS BINARY) IN ('NGN', 'USD', 'GBP', 'EUR', 'GHS', 'CAD', 'ZAR')");
                    table.CheckConstraint("CK_PlanRevisions_Kind", "(BudgetId IS NOT NULL AND Mode IS NULL AND Currency IS NOT NULL AND Amount IS NOT NULL AND Amount > 0 AND RolloverEnabled = 0)\nOR (BudgetId IS NULL AND Mode IS NOT NULL AND (\n    (CAST(Mode AS BINARY) = 'none' AND Currency IS NULL AND Amount IS NULL AND RolloverEnabled = 0)\n    OR (CAST(Mode AS BINARY) = 'manual' AND Currency IS NOT NULL AND Amount IS NOT NULL AND Amount > 0)\n    OR (CAST(Mode AS BINARY) = 'automatic' AND Currency IS NOT NULL AND Amount IS NULL)))");
                    table.CheckConstraint("CK_PlanRevisions_Spending", "SpentAtChange >= 0");
                    table.ForeignKey(
                        name: "FK_SpendingPlanRevisions_MonthlyBudgets_BudgetId_UserId",
                        columns: x => new { x.BudgetId, x.UserId },
                        principalTable: "MonthlyBudgets",
                        principalColumns: new[] { "Id", "UserId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SpendingPlanRevisions_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_MonthlyBudgets_UserId_ClientSubmissionId",
                table: "MonthlyBudgets",
                columns: new[] { "UserId", "ClientSubmissionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MonthlyBudgets_UserId_Month_Currency_ActiveSlot",
                table: "MonthlyBudgets",
                columns: new[] { "UserId", "Month", "Currency", "ActiveSlot" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SpendingPlanRevisions_BudgetId_UserId",
                table: "SpendingPlanRevisions",
                columns: new[] { "BudgetId", "UserId" });

            migrationBuilder.CreateIndex(
                name: "IX_SpendingPlanRevisions_UserId_BudgetId_EffectiveOn_Id",
                table: "SpendingPlanRevisions",
                columns: new[] { "UserId", "BudgetId", "EffectiveOn", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SpendingPlanRevisions");

            migrationBuilder.DropTable(
                name: "MonthlyBudgets");
        }
    }
}
