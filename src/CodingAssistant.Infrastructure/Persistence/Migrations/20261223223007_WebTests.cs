using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WebTests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "web_test_lists",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    plan_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    specification_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    model_digest = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    tests_json = table.Column<string>(type: "TEXT", maxLength: 65536, nullable: true),
                    tests_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    proposed_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    error_code = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    job_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    updated_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_web_test_lists", x => x.id);
                    table.CheckConstraint("ck_web_test_lists_status", "status IN ('Writing','Proposed','Approved','Failed','Interrupted')");
                    table.CheckConstraint("ck_web_test_lists_tests", "(status IN ('Proposed','Approved')) = (tests_json IS NOT NULL AND tests_sha256 IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_web_test_lists_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "web_test_runs",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    list_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    list_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    review_binding_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    permission = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    pins_json = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    stage = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    report_json = table.Column<string>(type: "TEXT", maxLength: 100000, nullable: true),
                    container_removed = table.Column<bool>(type: "INTEGER", nullable: false),
                    job_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    started_utc = table.Column<string>(type: "TEXT", nullable: false),
                    finished_utc = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_web_test_runs", x => x.id);
                    table.CheckConstraint("ck_web_test_runs_lifecycle", "(state = 'Running' AND report_json IS NULL AND finished_utc IS NULL) OR (state = 'Recorded' AND report_json IS NOT NULL AND finished_utc IS NOT NULL) OR (state = 'Interrupted' AND report_json IS NULL AND finished_utc IS NOT NULL)");
                    table.CheckConstraint("ck_web_test_runs_state", "state IN ('Running','Recorded','Interrupted')");
                    table.ForeignKey(
                        name: "FK_web_test_runs_engineering_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_web_test_runs_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_web_test_runs_web_test_lists_list_id",
                        column: x => x.list_id,
                        principalTable: "web_test_lists",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_web_test_lists_recent",
                table: "web_test_lists",
                columns: new[] { "project_id", "plan_sha256", "created_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_web_test_lists_writing",
                table: "web_test_lists",
                column: "project_id",
                unique: true,
                filter: "status = 'Writing'");

            migrationBuilder.CreateIndex(
                name: "IX_web_test_runs_list_id",
                table: "web_test_runs",
                column: "list_id");

            migrationBuilder.CreateIndex(
                name: "ix_web_test_runs_recent",
                table: "web_test_runs",
                columns: new[] { "project_id", "started_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_web_test_runs_run_id",
                table: "web_test_runs",
                column: "run_id");

            migrationBuilder.CreateIndex(
                name: "ix_web_test_runs_running",
                table: "web_test_runs",
                column: "project_id",
                unique: true,
                filter: "state = 'Running'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "web_test_runs");

            migrationBuilder.DropTable(
                name: "web_test_lists");
        }
    }
}
