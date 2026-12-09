using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CretFlow.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class OAuthClient : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FailureDetail",
                table: "PendingAuthorizations",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FailureReason",
                table: "PendingAuthorizations",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OAuthError",
                table: "PendingAuthorizations",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderErrorCodes",
                table: "PendingAuthorizations",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "Version",
                table: "Connections",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FailureDetail",
                table: "PendingAuthorizations");

            migrationBuilder.DropColumn(
                name: "FailureReason",
                table: "PendingAuthorizations");

            migrationBuilder.DropColumn(
                name: "OAuthError",
                table: "PendingAuthorizations");

            migrationBuilder.DropColumn(
                name: "ProviderErrorCodes",
                table: "PendingAuthorizations");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "Connections");
        }
    }
}
