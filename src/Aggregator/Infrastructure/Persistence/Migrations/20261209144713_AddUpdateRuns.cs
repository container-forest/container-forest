using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ContainerForest.Aggregator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUpdateRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UpdateRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    StartedBy = table.Column<Guid>(type: "TEXT", nullable: true),
                    StartedByName = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    FinishedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    Channel = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    TargetTag = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    TargetLabel = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    AggregatorEnvironmentId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Step = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    StepState = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    StepStartedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    StepMessage = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    BackupPath = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    BackupHostPath = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    BackupSizeBytes = table.Column<long>(type: "INTEGER", nullable: true),
                    UploadBackup = table.Column<bool>(type: "INTEGER", nullable: false),
                    BackupObjectKey = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    BackupDeleted = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UpdateRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UpdateRuns_Users_StartedBy",
                        column: x => x.StartedBy,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "UpdateRunItems",
                columns: table => new
                {
                    Sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdateRunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Component = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    EnvironmentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    EnvironmentName = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ContainerId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ContainerName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Project = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    Service = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    Image = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    FromLabel = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    State = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Message = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    AgentUpdateId = table.Column<string>(type: "TEXT", maxLength: 36, nullable: true),
                    Log = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: true),
                    ChangedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UpdateRunItems", x => new { x.UpdateRunId, x.Sequence });
                    table.ForeignKey(
                        name: "FK_UpdateRunItems_UpdateRuns_UpdateRunId",
                        column: x => x.UpdateRunId,
                        principalTable: "UpdateRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UpdateRuns_CreatedAt",
                table: "UpdateRuns",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_UpdateRuns_StartedBy",
                table: "UpdateRuns",
                column: "StartedBy");

            migrationBuilder.CreateIndex(
                name: "IX_UpdateRuns_Status",
                table: "UpdateRuns",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UpdateRunItems");

            migrationBuilder.DropTable(
                name: "UpdateRuns");
        }
    }
}
