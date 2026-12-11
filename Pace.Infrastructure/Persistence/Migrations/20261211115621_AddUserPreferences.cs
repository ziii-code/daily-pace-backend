using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pace.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUserPreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UserPreferences",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false),
                    Theme = table.Column<string>(type: "varchar(6)", maxLength: 6, nullable: false, defaultValue: "system"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", precision: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserPreferences", x => x.UserId);
                    table.CheckConstraint("CK_UserPreferences_Theme", "CAST(`Theme` AS BINARY) IN ('system', 'light', 'dark')");
                    table.ForeignKey(
                        name: "FK_UserPreferences_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.Sql("""
                INSERT INTO `UserPreferences` (`UserId`, `Theme`, `CreatedAt`, `UpdatedAt`)
                SELECT u.`Id`, 'system', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)
                FROM `Users` u
                LEFT JOIN `UserPreferences` p ON p.`UserId` = u.`Id`
                WHERE p.`UserId` IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UserPreferences");
        }
    }
}
