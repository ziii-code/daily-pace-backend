using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pace.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBrowserSessionCredential : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "BrowserCredentialHash",
                table: "UserSessions",
                type: "binary(32)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserSessions_BrowserCredentialHash",
                table: "UserSessions",
                column: "BrowserCredentialHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_UserSessions_BrowserCredentialHash",
                table: "UserSessions");

            migrationBuilder.DropColumn(
                name: "BrowserCredentialHash",
                table: "UserSessions");
        }
    }
}
