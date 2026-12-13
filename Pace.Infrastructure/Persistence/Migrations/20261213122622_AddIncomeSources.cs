using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pace.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddIncomeSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SourceName",
                table: "Incomes",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "IncomeSourceId",
                table: "Expenses",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Incomes_Id_UserId_Currency",
                table: "Incomes",
                columns: new[] { "Id", "UserId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_IncomeSourceId_UserId_Currency",
                table: "Expenses",
                columns: new[] { "IncomeSourceId", "UserId", "Currency" });

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_IncomeSourceId_UserId_DeletedAt_ExpenseDate",
                table: "Expenses",
                columns: new[] { "IncomeSourceId", "UserId", "DeletedAt", "ExpenseDate" });

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_Incomes_IncomeSourceId_UserId_Currency",
                table: "Expenses",
                columns: new[] { "IncomeSourceId", "UserId", "Currency" },
                principalTable: "Incomes",
                principalColumns: new[] { "Id", "UserId", "Currency" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_Incomes_IncomeSourceId_UserId_Currency",
                table: "Expenses");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Incomes_Id_UserId_Currency",
                table: "Incomes");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_IncomeSourceId_UserId_Currency",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_IncomeSourceId_UserId_DeletedAt_ExpenseDate",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "SourceName",
                table: "Incomes");

            migrationBuilder.DropColumn(
                name: "IncomeSourceId",
                table: "Expenses");
        }
    }
}
