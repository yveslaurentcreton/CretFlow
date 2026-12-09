using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CretFlow.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Connections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Connections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Provider = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Label = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    NormalizedLabel = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ClientId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    TenantId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Shape = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    CalendarAccess = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    RedirectChoice = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    ClientSecret = table.Column<string>(type: "TEXT", nullable: true),
                    SecretExpiresOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    AccountKey = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    AccountName = table.Column<string>(type: "TEXT", maxLength: 320, nullable: true),
                    RefreshToken = table.Column<string>(type: "TEXT", nullable: true),
                    GrantedScopes = table.Column<string>(type: "TEXT", nullable: false),
                    RequiredScopes = table.Column<string>(type: "TEXT", nullable: false),
                    State = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    ProviderCode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ConsentedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastRefreshAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    GrantExpiresAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    TargetCalendarId = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    TargetCalendarName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Connections", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ConnectionCalendars",
                columns: table => new
                {
                    CalendarId = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    ConnectionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConnectionCalendars", x => new { x.ConnectionId, x.CalendarId });
                    table.ForeignKey(
                        name: "FK_ConnectionCalendars_Connections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "Connections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PendingAuthorizations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ConnectionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StateHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    BrowserBindingHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PkceVerifier = table.Column<string>(type: "TEXT", nullable: false),
                    RedirectUri = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    RequestedScopes = table.Column<string>(type: "TEXT", nullable: false),
                    ReconfiguredSettings = table.Column<string>(type: "TEXT", nullable: true),
                    ReconfiguredClientSecret = table.Column<string>(type: "TEXT", nullable: true),
                    ReconfiguredSecretExpiresOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    ReconfiguredRequiredScopes = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UsedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Outcome = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    ProviderCode = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ProviderDescription = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PendingAuthorizations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PendingAuthorizations_Connections_ConnectionId",
                        column: x => x.ConnectionId,
                        principalTable: "Connections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Connections_NormalizedLabel",
                table: "Connections",
                column: "NormalizedLabel",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Connections_Provider_ClientId_AccountKey",
                table: "Connections",
                columns: new[] { "Provider", "ClientId", "AccountKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PendingAuthorizations_ConnectionId",
                table: "PendingAuthorizations",
                column: "ConnectionId");

            migrationBuilder.CreateIndex(
                name: "IX_PendingAuthorizations_CreatedAt",
                table: "PendingAuthorizations",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_PendingAuthorizations_StateHash",
                table: "PendingAuthorizations",
                column: "StateHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ConnectionCalendars");

            migrationBuilder.DropTable(
                name: "PendingAuthorizations");

            migrationBuilder.DropTable(
                name: "Connections");
        }
    }
}
