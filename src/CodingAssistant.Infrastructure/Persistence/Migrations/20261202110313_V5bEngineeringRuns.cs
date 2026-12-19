using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V5bEngineeringRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "engineering_runs",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    plan_revision = table.Column<int>(type: "INTEGER", nullable: false),
                    plan_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    specification_version = table.Column<int>(type: "INTEGER", nullable: false),
                    specification_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    architecture_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    phase = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    error_code = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    job_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    updated_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engineering_runs", x => x.id);
                    table.CheckConstraint("ck_engineering_runs_status", "status IN ('Running','Generated','Failed','Interrupted')");
                    table.ForeignKey(
                        name: "FK_engineering_runs_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "atlas_ledger",
                columns: table => new
                {
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    work_item_id = table.Column<string>(type: "TEXT", maxLength: 48, nullable: false),
                    source_revision = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    changes_json = table.Column<string>(type: "TEXT", nullable: false),
                    delta_json = table.Column<string>(type: "TEXT", nullable: true),
                    graph_json = table.Column<string>(type: "TEXT", maxLength: 4000000, nullable: true),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_atlas_ledger", x => new { x.run_id, x.sequence });
                    table.CheckConstraint("ck_atlas_ledger_sequence", "sequence > 0");
                    table.ForeignKey(
                        name: "FK_atlas_ledger_engineering_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "engineering_messages",
                columns: table => new
                {
                    sequence = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    work_item_id = table.Column<string>(type: "TEXT", maxLength: 48, nullable: false),
                    kind = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    from_role = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    to_role = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    plan_revision = table.Column<int>(type: "INTEGER", nullable: false),
                    plan_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    specification_version = table.Column<int>(type: "INTEGER", nullable: false),
                    specification_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    architecture_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engineering_messages", x => x.sequence);
                    table.CheckConstraint("ck_engineering_messages_from_role", "from_role IN ('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')");
                    table.CheckConstraint("ck_engineering_messages_kind", "kind IN ('TaskAssignment','TaskCompleted')");
                    table.CheckConstraint("ck_engineering_messages_to_role", "to_role IN ('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')");
                    table.ForeignKey(
                        name: "FK_engineering_messages_engineering_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_engineering_messages_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "engineering_run_events",
                columns: table => new
                {
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    kind = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    detail = table.Column<string>(type: "TEXT", maxLength: 180, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engineering_run_events", x => new { x.run_id, x.sequence });
                    table.CheckConstraint("ck_engineering_run_events_sequence", "sequence > 0");
                    table.ForeignKey(
                        name: "FK_engineering_run_events_engineering_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "engineering_run_files",
                columns: table => new
                {
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    path = table.Column<string>(type: "TEXT", maxLength: 140, nullable: false, collation: "NOCASE"),
                    purpose = table.Column<string>(type: "TEXT", maxLength: 240, nullable: false),
                    content = table.Column<string>(type: "TEXT", maxLength: 16001, nullable: false),
                    sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    work_item_id = table.Column<string>(type: "TEXT", maxLength: 48, nullable: false),
                    updated_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engineering_run_files", x => new { x.run_id, x.path });
                    table.ForeignKey(
                        name: "FK_engineering_run_files_engineering_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "engineering_run_tasks",
                columns: table => new
                {
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    work_item_id = table.Column<string>(type: "TEXT", maxLength: 48, nullable: false),
                    ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                    title = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    summary = table.Column<string>(type: "TEXT", maxLength: 1600, nullable: true),
                    started_utc = table.Column<string>(type: "TEXT", nullable: true),
                    completed_utc = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engineering_run_tasks", x => new { x.run_id, x.work_item_id });
                    table.CheckConstraint("ck_engineering_run_tasks_status", "status IN ('Pending','Running','Completed','Failed','Interrupted')");
                    table.ForeignKey(
                        name: "FK_engineering_run_tasks_engineering_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_engineering_messages_project_id_sequence",
                table: "engineering_messages",
                columns: new[] { "project_id", "sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_engineering_messages_run_id_work_item_id_kind",
                table: "engineering_messages",
                columns: new[] { "run_id", "work_item_id", "kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_engineering_run_tasks_run_id_ordinal",
                table: "engineering_run_tasks",
                columns: new[] { "run_id", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_engineering_runs_active",
                table: "engineering_runs",
                column: "project_id",
                unique: true,
                filter: "status = 'Running'");

            migrationBuilder.CreateIndex(
                name: "ix_engineering_runs_recent",
                table: "engineering_runs",
                columns: new[] { "project_id", "created_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "atlas_ledger");

            migrationBuilder.DropTable(
                name: "engineering_messages");

            migrationBuilder.DropTable(
                name: "engineering_run_events");

            migrationBuilder.DropTable(
                name: "engineering_run_files");

            migrationBuilder.DropTable(
                name: "engineering_run_tasks");

            migrationBuilder.DropTable(
                name: "engineering_runs");
        }
    }
}
