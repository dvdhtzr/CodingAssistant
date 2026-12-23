using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RepositoryRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "repository_runs",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    import_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    permission = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    targets_json = table.Column<string>(type: "TEXT", maxLength: 20000, nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    step = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    step_part = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    outcome = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    report_json = table.Column<string>(type: "TEXT", maxLength: 1000000, nullable: true),
                    containers_removed = table.Column<bool>(type: "INTEGER", nullable: false),
                    job_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    started_utc = table.Column<string>(type: "TEXT", nullable: false),
                    finished_utc = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_repository_runs", x => x.id);
                    table.CheckConstraint("ck_repository_runs_lifecycle", "(state = 'Running' AND report_json IS NULL AND outcome IS NULL AND finished_utc IS NULL) OR (state = 'Recorded' AND report_json IS NOT NULL AND outcome IS NOT NULL AND finished_utc IS NOT NULL) OR (state = 'Interrupted' AND report_json IS NULL AND outcome IS NULL AND finished_utc IS NOT NULL)");
                    table.CheckConstraint("ck_repository_runs_state", "state IN ('Running','Recorded','Interrupted')");
                    table.ForeignKey(
                        name: "FK_repository_runs_atlas_imports_import_id",
                        column: x => x.import_id,
                        principalTable: "atlas_imports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_repository_runs_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_repository_runs_import_id",
                table: "repository_runs",
                column: "import_id");

            migrationBuilder.CreateIndex(
                name: "ix_repository_runs_recent",
                table: "repository_runs",
                columns: new[] { "project_id", "import_id", "started_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_repository_runs_running",
                table: "repository_runs",
                column: "state",
                unique: true,
                filter: "state = 'Running'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "repository_runs");
        }
    }
}
