using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CretFlow.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class RunItemBeforeKept : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A field recorded before this migration counts as kept: its before is what the item recorded.
            migrationBuilder.AddColumn<bool>(
                name: "BeforeKept",
                table: "RunItemFields",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BeforeKept",
                table: "RunItemFields");
        }
    }
}
