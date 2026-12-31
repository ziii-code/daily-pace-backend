using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Pace.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PersistentCredentialCounters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CredentialCounters",
                columns: table => new
                {
                    Policy = table.Column<int>(type: "int", nullable: false),
                    Bucket = table.Column<int>(type: "int", nullable: false),
                    Digest = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CredentialCounters", x => new { x.Policy, x.Bucket, x.Digest });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.InsertData(
                table: "CredentialCounters",
                columns: new[] { "Bucket", "Digest", "Policy", "Attempts", "ExpiresAt" },
                values: new object[,]
                {
                    { 0, "", 1, 0, null },
                    { 0, "", 2, 0, null }
                });

            migrationBuilder.CreateIndex(
                name: "IX_CredentialCounters_Policy_ExpiresAt",
                table: "CredentialCounters",
                columns: new[] { "Policy", "ExpiresAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CredentialCounters");
        }
    }
}
