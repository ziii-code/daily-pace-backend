using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pace.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationPreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ApproachingLimitAlert",
                table: "UserPreferences",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "DailySpendingReminder",
                table: "UserPreferences",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "EndOfDaySummary",
                table: "UserPreferences",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "NotificationsEnabled",
                table: "UserPreferences",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "OverdueReminderAlerts",
                table: "UserPreferences",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "OverspendingAlert",
                table: "UserPreferences",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "PersonalRemindersEnabled",
                table: "UserPreferences",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "RemainingBalanceReminder",
                table: "UserPreferences",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "SavingsGoalReminder",
                table: "UserPreferences",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "SpendingStreakReminder",
                table: "UserPreferences",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "UpcomingReminderAlerts",
                table: "UserPreferences",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "WeeklySpendingReport",
                table: "UserPreferences",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ApproachingLimitAlert",
                table: "UserPreferences");

            migrationBuilder.DropColumn(
                name: "DailySpendingReminder",
                table: "UserPreferences");

            migrationBuilder.DropColumn(
                name: "EndOfDaySummary",
                table: "UserPreferences");

            migrationBuilder.DropColumn(
                name: "NotificationsEnabled",
                table: "UserPreferences");

            migrationBuilder.DropColumn(
                name: "OverdueReminderAlerts",
                table: "UserPreferences");

            migrationBuilder.DropColumn(
                name: "OverspendingAlert",
                table: "UserPreferences");

            migrationBuilder.DropColumn(
                name: "PersonalRemindersEnabled",
                table: "UserPreferences");

            migrationBuilder.DropColumn(
                name: "RemainingBalanceReminder",
                table: "UserPreferences");

            migrationBuilder.DropColumn(
                name: "SavingsGoalReminder",
                table: "UserPreferences");

            migrationBuilder.DropColumn(
                name: "SpendingStreakReminder",
                table: "UserPreferences");

            migrationBuilder.DropColumn(
                name: "UpcomingReminderAlerts",
                table: "UserPreferences");

            migrationBuilder.DropColumn(
                name: "WeeklySpendingReport",
                table: "UserPreferences");
        }
    }
}
