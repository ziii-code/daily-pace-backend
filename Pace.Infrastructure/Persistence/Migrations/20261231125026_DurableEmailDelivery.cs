using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Pace.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DurableEmailDelivery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EmailCapacityCounters",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Active = table.Column<int>(type: "int", nullable: false),
                    PausedUntil = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailCapacityCounters", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "EmailDeliveryRequests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    Purpose = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    AvailableAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    LeaseId = table.Column<Guid>(type: "char(36)", nullable: true),
                    LeaseExpiresAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    LastFailureCode = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: true),
                    KeyId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    Nonce = table.Column<byte[]>(type: "binary(12)", nullable: true),
                    Tag = table.Column<byte[]>(type: "binary(16)", nullable: true),
                    Ciphertext = table.Column<byte[]>(type: "blob", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailDeliveryRequests", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "EmailOutbox",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false),
                    ChallengeId = table.Column<Guid>(type: "char(36)", nullable: true),
                    DeduplicationKey = table.Column<Guid>(type: "char(36)", nullable: false),
                    ProviderMessageId = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true),
                    Purpose = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    AvailableAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    LeaseId = table.Column<Guid>(type: "char(36)", nullable: true),
                    LeaseExpiresAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    LastFailureCode = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: true),
                    KeyId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    Nonce = table.Column<byte[]>(type: "binary(12)", nullable: true),
                    Tag = table.Column<byte[]>(type: "binary(16)", nullable: true),
                    Ciphertext = table.Column<byte[]>(type: "blob", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailOutbox", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.InsertData(
                table: "EmailCapacityCounters",
                columns: new[] { "Id", "Active", "PausedUntil" },
                values: new object[,]
                {
                    { 1, 0, null },
                    { 2, 0, null },
                    { 3, 0, null }
                });

            migrationBuilder.CreateIndex(
                name: "IX_EmailDeliveryRequests_CompletedAt_AvailableAt_Id",
                table: "EmailDeliveryRequests",
                columns: new[] { "CompletedAt", "AvailableAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailDeliveryRequests_KeyId_Nonce",
                table: "EmailDeliveryRequests",
                columns: new[] { "KeyId", "Nonce" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmailDeliveryRequests_Status_LeaseExpiresAt",
                table: "EmailDeliveryRequests",
                columns: new[] { "Status", "LeaseExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailOutbox_CompletedAt_AvailableAt_Id",
                table: "EmailOutbox",
                columns: new[] { "CompletedAt", "AvailableAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailOutbox_DeduplicationKey",
                table: "EmailOutbox",
                column: "DeduplicationKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmailOutbox_KeyId_Nonce",
                table: "EmailOutbox",
                columns: new[] { "KeyId", "Nonce" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmailOutbox_Status_LeaseExpiresAt",
                table: "EmailOutbox",
                columns: new[] { "Status", "LeaseExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_EmailOutbox_UserId_ChallengeId",
                table: "EmailOutbox",
                columns: new[] { "UserId", "ChallengeId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EmailCapacityCounters");

            migrationBuilder.DropTable(
                name: "EmailDeliveryRequests");

            migrationBuilder.DropTable(
                name: "EmailOutbox");
        }
    }
}
