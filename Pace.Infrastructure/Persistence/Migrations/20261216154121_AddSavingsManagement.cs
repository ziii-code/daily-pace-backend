using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pace.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSavingsManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SavingsPlans",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false),
                    ClientSubmissionId = table.Column<Guid>(type: "char(36)", nullable: false),
                    SubmissionDigest = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    Type = table.Column<string>(type: "varchar(12)", maxLength: 12, nullable: false),
                    Name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    Currency = table.Column<string>(type: "varchar(3)", maxLength: 3, nullable: false),
                    TargetAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    TargetDate = table.Column<DateTime>(type: "date", nullable: true),
                    ExpectedContributionAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    StartDate = table.Column<DateTime>(type: "date", nullable: false),
                    Frequency = table.Column<string>(type: "varchar(8)", maxLength: 8, nullable: false),
                    InitialSavedAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ReminderTime = table.Column<TimeSpan>(type: "time", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: false),
                    CompletedOn = table.Column<DateTime>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavingsPlans", x => x.Id);
                    table.UniqueConstraint("AK_SavingsPlans_Id_UserId", x => new { x.Id, x.UserId });
                    table.CheckConstraint("CK_SavingsPlans_Currency", "CAST(Currency AS BINARY) IN ('NGN', 'USD', 'GBP', 'EUR', 'GHS', 'CAD', 'ZAR')");
                    table.CheckConstraint("CK_SavingsPlans_Dates", "(TargetDate IS NULL OR TargetDate >= StartDate) AND (CompletedOn IS NULL OR (CompletedOn >= StartDate AND TargetAmount IS NOT NULL))");
                    table.CheckConstraint("CK_SavingsPlans_Frequency", "CAST(Frequency AS BINARY) IN ('daily', 'weekly', 'monthly', 'flexible')");
                    table.CheckConstraint("CK_SavingsPlans_Money", "InitialSavedAmount >= 0 AND (TargetAmount IS NULL OR TargetAmount > 0) AND (ExpectedContributionAmount IS NULL OR ExpectedContributionAmount > 0)");
                    table.CheckConstraint("CK_SavingsPlans_Name", "CHAR_LENGTH(TRIM(Name)) > 0");
                    table.CheckConstraint("CK_SavingsPlans_Reminder", "TIME_TO_SEC(ReminderTime) BETWEEN 0 AND 86340 AND MOD(TIME_TO_SEC(ReminderTime), 60) = 0");
                    table.CheckConstraint("CK_SavingsPlans_Type", "CAST(Type AS BINARY) IN ('target_based', 'general') AND (Type = 'general' OR TargetAmount IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_SavingsPlans_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "SavingsContributions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false),
                    PlanId = table.Column<Guid>(type: "char(36)", nullable: false),
                    ClientSubmissionId = table.Column<Guid>(type: "char(36)", nullable: false),
                    SubmissionDigest = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    ContributionDate = table.Column<DateTime>(type: "date", nullable: false),
                    Notes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavingsContributions", x => x.Id);
                    table.CheckConstraint("CK_SavingsContributions_Amount", "Amount > 0");
                    table.ForeignKey(
                        name: "FK_SavingsContributions_SavingsPlans_PlanId_UserId",
                        columns: x => new { x.PlanId, x.UserId },
                        principalTable: "SavingsPlans",
                        principalColumns: new[] { "Id", "UserId" },
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_SavingsContributions_PlanId_UserId_ContributionDate_CreatedA~",
                table: "SavingsContributions",
                columns: new[] { "PlanId", "UserId", "ContributionDate", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_SavingsContributions_UserId_ClientSubmissionId",
                table: "SavingsContributions",
                columns: new[] { "UserId", "ClientSubmissionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SavingsPlans_UserId_ClientSubmissionId",
                table: "SavingsPlans",
                columns: new[] { "UserId", "ClientSubmissionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SavingsPlans_UserId_CreatedAt_Id",
                table: "SavingsPlans",
                columns: new[] { "UserId", "CreatedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_SavingsPlans_UserId_Currency",
                table: "SavingsPlans",
                columns: new[] { "UserId", "Currency" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SavingsContributions");

            migrationBuilder.DropTable(
                name: "SavingsPlans");
        }
    }
}
