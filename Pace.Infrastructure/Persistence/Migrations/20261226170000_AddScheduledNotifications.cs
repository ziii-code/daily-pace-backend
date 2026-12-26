using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pace.Infrastructure.Persistence.Migrations;

public partial class AddScheduledNotifications : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("Schedule", "UserPreferences", type: "longtext", nullable: true);
        migrationBuilder.AddColumn<string>("Summary", "FinancialNotifications", type: "longtext", nullable: true);
        migrationBuilder.AddColumn<Guid>("SavingsPlanId", "FinancialNotifications", type: "char(36)", nullable: true);
        // Existing accounts were scheduled for midnight. Re-evaluate today's new time slots.
        migrationBuilder.Sql("UPDATE UserPreferences SET NextFinancialCheckUtc = NULL WHERE NotificationsEnabled = TRUE");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("SavingsPlanId", "FinancialNotifications");
        migrationBuilder.DropColumn("Summary", "FinancialNotifications");
        migrationBuilder.DropColumn("Schedule", "UserPreferences");
    }
}
