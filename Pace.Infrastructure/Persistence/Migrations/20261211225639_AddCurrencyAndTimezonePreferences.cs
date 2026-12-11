using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pace.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCurrencyAndTimezonePreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Currency",
                table: "UserPreferences",
                type: "varchar(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "NGN");

            migrationBuilder.AddColumn<string>(
                name: "Timezone",
                table: "UserPreferences",
                type: "varchar(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "Africa/Lagos");

            migrationBuilder.AddCheckConstraint(
                name: "CK_UserPreferences_Currency",
                table: "UserPreferences",
                sql: "CAST(`Currency` AS BINARY) IN ('NGN', 'USD', 'GBP', 'EUR', 'GHS', 'CAD', 'ZAR')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_UserPreferences_Timezone",
                table: "UserPreferences",
                sql: "CHAR_LENGTH(TRIM(`Timezone`)) > 0 AND `Timezone` NOT LIKE '+%' AND `Timezone` NOT LIKE '-%'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_UserPreferences_Currency",
                table: "UserPreferences");

            migrationBuilder.DropCheckConstraint(
                name: "CK_UserPreferences_Timezone",
                table: "UserPreferences");

            migrationBuilder.DropColumn(
                name: "Currency",
                table: "UserPreferences");

            migrationBuilder.DropColumn(
                name: "Timezone",
                table: "UserPreferences");
        }
    }
}
