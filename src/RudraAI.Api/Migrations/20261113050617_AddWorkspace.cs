using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RudraAI.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkspace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WorkspaceRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProjectPath = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Prompt = table.Column<string>(type: "text", nullable: false),
                    Mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    PlanJson = table.Column<string>(type: "text", nullable: true),
                    ModelSlug = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    PromptTokens = table.Column<int>(type: "integer", nullable: false),
                    CompletionTokens = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkspaceRuns_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "WorkspaceChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    RunId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProjectPath = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    PreviousPath = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    BackupPath = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    BeforeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    AfterHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    IsUndone = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkspaceChanges_WorkspaceRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "WorkspaceRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "WorkspaceSteps",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Index = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Summary = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Detail = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceSteps", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkspaceSteps_WorkspaceRuns_RunId",
                        column: x => x.RunId,
                        principalTable: "WorkspaceRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceChanges_ProjectPath_CreatedAt",
                table: "WorkspaceChanges",
                columns: new[] { "ProjectPath", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceChanges_RunId",
                table: "WorkspaceChanges",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceRuns_ProjectPath_CreatedAt",
                table: "WorkspaceRuns",
                columns: new[] { "ProjectPath", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceRuns_UserId",
                table: "WorkspaceRuns",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceSteps_RunId_Index",
                table: "WorkspaceSteps",
                columns: new[] { "RunId", "Index" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WorkspaceChanges");

            migrationBuilder.DropTable(
                name: "WorkspaceSteps");

            migrationBuilder.DropTable(
                name: "WorkspaceRuns");
        }
    }
}
