using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pace.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPasswordRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PasswordResetAttempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PasswordResetAttempts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PasswordResetAttempts_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "PasswordResetChallenges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false),
                    CodeDigest = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: false),
                    IncorrectAttempts = table.Column<int>(type: "int", nullable: false),
                    CodeUsedAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: true),
                    InvalidatedAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: true),
                    GrantDigest = table.Column<byte[]>(type: "binary(32)", nullable: true),
                    GrantExpiresAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: true),
                    GrantUsedAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PasswordResetChallenges", x => x.Id);
                    table.CheckConstraint("CK_PasswordReset_Attempts", "`IncorrectAttempts` BETWEEN 0 AND 5");
                    table.CheckConstraint("CK_PasswordReset_Expiry", "`ExpiresAt` > `CreatedAt`");
                    table.CheckConstraint("CK_PasswordReset_Grant", "((`GrantDigest` IS NULL) = (`CodeUsedAt` IS NULL)) AND\n((`GrantExpiresAt` IS NULL) = (`CodeUsedAt` IS NULL)) AND\n(`GrantExpiresAt` IS NULL OR `GrantExpiresAt` > `CodeUsedAt`) AND\n(`GrantUsedAt` IS NULL OR `GrantDigest` IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_PasswordResetChallenges_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetAttempts_UserId_CreatedAt",
                table: "PasswordResetAttempts",
                columns: new[] { "UserId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetChallenges_UserId_CreatedAt",
                table: "PasswordResetChallenges",
                columns: new[] { "UserId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PasswordResetAttempts");

            migrationBuilder.DropTable(
                name: "PasswordResetChallenges");
        }
    }
}
