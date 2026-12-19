using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    public partial class V6bTaskBuilds : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "task_builds",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    request_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    contract_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    contract_json = table.Column<string>(type: "TEXT", maxLength: 24576, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    updated_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_task_builds", x => x.id);
                    table.CheckConstraint("ck_task_builds_status", "status IN ('Prepared','ScopeAcknowledged','Cancelled')");
                    table.ForeignKey(
                        name: "FK_task_builds_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "task_build_events",
                columns: table => new
                {
                    build_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    kind = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_task_build_events", x => new { x.build_id, x.sequence });
                    table.CheckConstraint("ck_task_build_events_sequence", "sequence > 0");
                    table.ForeignKey(
                        name: "FK_task_build_events_task_builds_build_id",
                        column: x => x.build_id,
                        principalTable: "task_builds",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_task_builds_recent",
                table: "task_builds",
                columns: new[] { "project_id", "created_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_task_builds_request_id",
                table: "task_builds",
                column: "request_id",
                unique: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "task_build_events");
            migrationBuilder.DropTable(name: "task_builds");
        }
    }
}
