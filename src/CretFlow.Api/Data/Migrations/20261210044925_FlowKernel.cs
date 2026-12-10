using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CretFlow.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class FlowKernel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FlowDefaults",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    DaysBack = table.Column<int>(type: "INTEGER", nullable: false),
                    DaysAhead = table.Column<int>(type: "INTEGER", nullable: false),
                    IntervalMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    DetailLevel = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    UnansweredMark = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    TentativeMark = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    DeclinedMark = table.Column<string>(type: "TEXT", maxLength: 8, nullable: false),
                    MirrorDeclined = table.Column<bool>(type: "INTEGER", nullable: false),
                    PrivateAppointments = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Reminders = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    GuardMinimum = table.Column<int>(type: "INTEGER", nullable: false),
                    GuardPercent = table.Column<int>(type: "INTEGER", nullable: false),
                    MarkerEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    MarkerDelayMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    TitleRetentionDays = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FlowDefaults", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Flows",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    State = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    PauseReason = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    PausedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DefinitionJson = table.Column<string>(type: "TEXT", nullable: false),
                    DefinitionVersion = table.Column<long>(type: "INTEGER", nullable: false),
                    DefinitionSavedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CursorJson = table.Column<string>(type: "TEXT", nullable: true),
                    LastRebaselineAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    NextRebaselineAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    NextDueAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastRunAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastSuccessAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    GuardWaivedForNextRun = table.Column<bool>(type: "INTEGER", nullable: false),
                    MarkerEventId = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    MarkerDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    MarkerGeneration = table.Column<int>(type: "INTEGER", nullable: false),
                    DeletionChoice = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Flows", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FlowVersions",
                columns: table => new
                {
                    FlowId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    SavedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DefinitionJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FlowVersions", x => new { x.FlowId, x.Version });
                    table.ForeignKey(
                        name: "FK_FlowVersions_Flows_FlowId",
                        column: x => x.FlowId,
                        principalTable: "Flows",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "FlowDefaults",
                columns: new[] { "Id", "DaysAhead", "DaysBack", "DeclinedMark", "DetailLevel", "GuardMinimum", "GuardPercent", "IntervalMinutes", "MarkerDelayMinutes", "MarkerEnabled", "MirrorDeclined", "PrivateAppointments", "Reminders", "TentativeMark", "TitleRetentionDays", "UnansweredMark" },
                values: new object[] { 1, 120, 7, "[x]", "TitleTimeLocation", 20, 25, 2, 30, true, false, "Mask", "None", "[~]", 30, "[?]" });

            migrationBuilder.CreateIndex(
                name: "IX_Flows_NextDueAt",
                table: "Flows",
                column: "NextDueAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FlowDefaults");

            migrationBuilder.DropTable(
                name: "FlowVersions");

            migrationBuilder.DropTable(
                name: "Flows");
        }
    }
}
