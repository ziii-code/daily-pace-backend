using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pace.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EnforceExpenseDeletionConsistency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "CK_Expenses_DeletionTimestamp",
                table: "Expenses",
                sql: "DeletedAt IS NULL OR (DeletedAt = UpdatedAt AND DeletedAt >= CreatedAt)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Expenses_DeletionTimestamp",
                table: "Expenses");
        }
    }
}
