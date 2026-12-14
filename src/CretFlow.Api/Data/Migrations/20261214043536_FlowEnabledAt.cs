using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CretFlow.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class FlowEnabledAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "EnabledAt",
                table: "Flows",
                type: "TEXT",
                nullable: true);

            // A flow enabled before this migration counts as enabled at its last run, or at its creation when it never
            // ran, so that one whose runs all fail becomes late (S-039).
            migrationBuilder.Sql("UPDATE \"Flows\" SET \"EnabledAt\" = COALESCE(\"LastRunAt\", \"CreatedAt\") WHERE \"State\" IN ('Active', 'Paused');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EnabledAt",
                table: "Flows");
        }
    }
}
