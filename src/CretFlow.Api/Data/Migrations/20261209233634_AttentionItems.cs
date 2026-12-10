using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CretFlow.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AttentionItems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ProviderErrorStage",
                table: "PendingAuthorizations",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AttentionItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SubjectKind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    SubjectId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FirstSeenAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastSeenAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ResolvedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Details = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttentionItems", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttentionItems_Open",
                table: "AttentionItems",
                columns: new[] { "Kind", "SubjectKind", "SubjectId" },
                unique: true,
                filter: "\"ResolvedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AttentionItems_ResolvedAt",
                table: "AttentionItems",
                column: "ResolvedAt");

            migrationBuilder.CreateIndex(
                name: "IX_AttentionItems_SubjectKind_SubjectId",
                table: "AttentionItems",
                columns: new[] { "SubjectKind", "SubjectId" });

            // A connection that already needs re-authorization (keys missing, before this migration) gets its item now,
            // with the connection's id as the item's, since it has exactly one.
            migrationBuilder.Sql(
                """
                INSERT INTO "AttentionItems" ("Id", "Kind", "SubjectKind", "SubjectId", "FirstSeenAt", "LastSeenAt", "ResolvedAt", "Details")
                SELECT "Id", 'connection.reauthorizationRequired', 'connection', "Id",
                    strftime('%Y-%m-%d %H:%M:%f', 'now'), strftime('%Y-%m-%d %H:%M:%f', 'now'), NULL,
                    json_object(
                        'reason', lower(substr("Reason", 1, 1)) || substr("Reason", 2),
                        'providerCode', "ProviderCode",
                        'action', 'reauthorize')
                FROM "Connections"
                WHERE "State" = 'ReauthorizationRequired';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttentionItems");

            migrationBuilder.DropColumn(
                name: "ProviderErrorStage",
                table: "PendingAuthorizations");
        }
    }
}
