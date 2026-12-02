using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    public partial class V7c2SmokeReceipts : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "source_smoke_receipts",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    request_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    plan_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    scope_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    lineage_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    review_binding_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    image_id = table.Column<string>(type: "TEXT", maxLength: 71, nullable: false),
                    archive_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    runner_source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    source_files = table.Column<int>(type: "INTEGER", nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    report_json = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: true),
                    cleanup_confirmed = table.Column<bool>(type: "INTEGER", nullable: false),
                    started_utc = table.Column<string>(type: "TEXT", nullable: false),
                    finished_utc = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_source_smoke_receipts", x => x.id);
                    table.CheckConstraint("ck_source_smoke_receipts_files", "source_files BETWEEN 1 AND 100");
                    table.CheckConstraint("ck_source_smoke_receipts_cleanup", "cleanup_confirmed IN (0,1)");
                    table.CheckConstraint("ck_source_smoke_receipts_lifecycle", "(state = 'Running' AND report_json IS NULL AND finished_utc IS NULL AND cleanup_confirmed = 0) OR (state = 'Recorded' AND report_json IS NOT NULL AND finished_utc IS NOT NULL) OR (state = 'Interrupted' AND report_json IS NULL AND finished_utc IS NOT NULL AND cleanup_confirmed = 0)");
                    table.CheckConstraint("ck_source_smoke_receipts_state", "state IN ('Running','Recorded','Interrupted')");
                    table.ForeignKey(
                        name: "FK_source_smoke_receipts_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_source_smoke_receipts_engineering_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_source_smoke_receipts_request_id",
                table: "source_smoke_receipts",
                column: "request_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_source_smoke_receipts_unresolved",
                table: "source_smoke_receipts",
                column: "project_id",
                unique: true,
                filter: "cleanup_confirmed = 0");

            migrationBuilder.CreateIndex(
                name: "ix_source_smoke_receipts_recent",
                table: "source_smoke_receipts",
                columns: new[] { "project_id", "run_id", "started_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_source_smoke_receipts_run_id",
                table: "source_smoke_receipts",
                column: "run_id");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "source_smoke_receipts");
        }
    }
}
