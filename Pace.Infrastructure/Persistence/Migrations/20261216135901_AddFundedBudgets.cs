using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pace.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFundedBudgets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "IncomeSourceId",
                table: "MonthlyBudgets",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Name",
                table: "MonthlyBudgets",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OpeningFundsId",
                table: "MonthlyBudgets",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BudgetId",
                table: "Expenses",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OpeningFundsId",
                table: "Expenses",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_MonthlyBudgets_Id_UserId_Currency",
                table: "MonthlyBudgets",
                columns: new[] { "Id", "UserId", "Currency" });

            migrationBuilder.CreateTable(
                name: "OpeningFunds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false),
                    ClientSubmissionId = table.Column<Guid>(type: "char(36)", nullable: false),
                    SubmissionDigest = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    Currency = table.Column<string>(type: "varchar(3)", maxLength: 3, nullable: false),
                    Label = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    EffectiveOn = table.Column<DateTime>(type: "date", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ArchivedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpeningFunds", x => x.Id);
                    table.UniqueConstraint("AK_OpeningFunds_Id_UserId_Currency", x => new { x.Id, x.UserId, x.Currency });
                    table.CheckConstraint("CK_OpeningFunds_Values", "Amount > 0 AND CHAR_LENGTH(TRIM(Label)) > 0 AND CAST(Currency AS BINARY) IN ('NGN', 'USD', 'GBP', 'EUR', 'GHS', 'CAD', 'ZAR')");
                    table.ForeignKey(
                        name: "FK_OpeningFunds_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_MonthlyBudgets_IncomeSourceId_UserId_Currency",
                table: "MonthlyBudgets",
                columns: new[] { "IncomeSourceId", "UserId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_MonthlyBudgets_OpeningFundsId_UserId_Currency",
                table: "MonthlyBudgets",
                columns: new[] { "OpeningFundsId", "UserId", "Currency" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_MonthlyBudgets_Funding",
                table: "MonthlyBudgets",
                sql: "(IncomeSourceId IS NULL OR OpeningFundsId IS NULL) AND ((IncomeSourceId IS NULL AND OpeningFundsId IS NULL AND Name IS NULL) OR (Name IS NOT NULL AND CHAR_LENGTH(TRIM(Name)) > 0 AND (IncomeSourceId IS NOT NULL OR OpeningFundsId IS NOT NULL)))");

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_BudgetId_DeletedAt_ExpenseDate",
                table: "Expenses",
                columns: new[] { "BudgetId", "DeletedAt", "ExpenseDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_BudgetId_UserId_Currency",
                table: "Expenses",
                columns: new[] { "BudgetId", "UserId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_OpeningFundsId_UserId_Currency",
                table: "Expenses",
                columns: new[] { "OpeningFundsId", "UserId", "Currency" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Expenses_Funding",
                table: "Expenses",
                sql: "(IncomeSourceId IS NOT NULL) + (OpeningFundsId IS NOT NULL) + (BudgetId IS NOT NULL) <= 1");

            migrationBuilder.CreateIndex(
                name: "IX_OpeningFunds_UserId_ClientSubmissionId",
                table: "OpeningFunds",
                columns: new[] { "UserId", "ClientSubmissionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OpeningFunds_UserId_EffectiveOn_Id",
                table: "OpeningFunds",
                columns: new[] { "UserId", "EffectiveOn", "Id" });

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_MonthlyBudgets_BudgetId_UserId_Currency",
                table: "Expenses",
                columns: new[] { "BudgetId", "UserId", "Currency" },
                principalTable: "MonthlyBudgets",
                principalColumns: new[] { "Id", "UserId", "Currency" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_OpeningFunds_OpeningFundsId_UserId_Currency",
                table: "Expenses",
                columns: new[] { "OpeningFundsId", "UserId", "Currency" },
                principalTable: "OpeningFunds",
                principalColumns: new[] { "Id", "UserId", "Currency" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_MonthlyBudgets_Incomes_IncomeSourceId_UserId_Currency",
                table: "MonthlyBudgets",
                columns: new[] { "IncomeSourceId", "UserId", "Currency" },
                principalTable: "Incomes",
                principalColumns: new[] { "Id", "UserId", "Currency" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_MonthlyBudgets_OpeningFunds_OpeningFundsId_UserId_Currency",
                table: "MonthlyBudgets",
                columns: new[] { "OpeningFundsId", "UserId", "Currency" },
                principalTable: "OpeningFunds",
                principalColumns: new[] { "Id", "UserId", "Currency" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_MonthlyBudgets_BudgetId_UserId_Currency",
                table: "Expenses");

            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_OpeningFunds_OpeningFundsId_UserId_Currency",
                table: "Expenses");

            migrationBuilder.DropForeignKey(
                name: "FK_MonthlyBudgets_Incomes_IncomeSourceId_UserId_Currency",
                table: "MonthlyBudgets");

            migrationBuilder.DropForeignKey(
                name: "FK_MonthlyBudgets_OpeningFunds_OpeningFundsId_UserId_Currency",
                table: "MonthlyBudgets");

            migrationBuilder.DropTable(
                name: "OpeningFunds");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_MonthlyBudgets_Id_UserId_Currency",
                table: "MonthlyBudgets");

            migrationBuilder.DropIndex(
                name: "IX_MonthlyBudgets_IncomeSourceId_UserId_Currency",
                table: "MonthlyBudgets");

            migrationBuilder.DropIndex(
                name: "IX_MonthlyBudgets_OpeningFundsId_UserId_Currency",
                table: "MonthlyBudgets");

            migrationBuilder.DropCheckConstraint(
                name: "CK_MonthlyBudgets_Funding",
                table: "MonthlyBudgets");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_BudgetId_DeletedAt_ExpenseDate",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_BudgetId_UserId_Currency",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_OpeningFundsId_UserId_Currency",
                table: "Expenses");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Expenses_Funding",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "IncomeSourceId",
                table: "MonthlyBudgets");

            migrationBuilder.DropColumn(
                name: "Name",
                table: "MonthlyBudgets");

            migrationBuilder.DropColumn(
                name: "OpeningFundsId",
                table: "MonthlyBudgets");

            migrationBuilder.DropColumn(
                name: "BudgetId",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "OpeningFundsId",
                table: "Expenses");
        }
    }
}
