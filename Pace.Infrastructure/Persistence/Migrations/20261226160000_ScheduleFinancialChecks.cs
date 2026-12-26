using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pace.Infrastructure.Persistence.Migrations;

public partial class ScheduleFinancialChecks : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "NextFinancialCheckUtc", table: "UserPreferences",
            type: "datetime(6)", precision: 6, nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_UserPreferences_NotificationsEnabled_NextFinancialCheckUtc",
            table: "UserPreferences", columns: new[] { "NotificationsEnabled", "NextFinancialCheckUtc" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_UserPreferences_NotificationsEnabled_NextFinancialCheckUtc", table: "UserPreferences");
        migrationBuilder.DropColumn(name: "NextFinancialCheckUtc", table: "UserPreferences");
    }
}
