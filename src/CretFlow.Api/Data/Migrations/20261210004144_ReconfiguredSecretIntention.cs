using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CretFlow.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReconfiguredSecretIntention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ReconfiguredSecretIntention",
                table: "PendingAuthorizations",
                type: "TEXT",
                maxLength: 32,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ReconfiguredSecretIntention",
                table: "PendingAuthorizations");
        }
    }
}
