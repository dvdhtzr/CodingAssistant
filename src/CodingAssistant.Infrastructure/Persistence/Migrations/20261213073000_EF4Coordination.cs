using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    public partial class EF4Coordination : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "coordination_grants",
                columns: table => new
                {
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    binding_json = table.Column<string>(type: "TEXT", maxLength: 16384, nullable: false),
                    binding_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    row_version = table.Column<int>(type: "INTEGER", nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    finished_utc = table.Column<string>(type: "TEXT", nullable: true),
                    stop_reason = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    phase = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    revision = table.Column<int>(type: "INTEGER", nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    expires_utc = table.Column<string>(type: "TEXT", nullable: false),
                    approved_utc = table.Column<string>(type: "TEXT", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_coordination_grants", x => new { x.project_id, x.id });
                    table.CheckConstraint("ck_coordination_grants_revision", "revision >= 1");
                    table.CheckConstraint("ck_coordination_grants_row_version", "row_version >= 1");
                    table.CheckConstraint("ck_coordination_grants_binding_json_size", "length(binding_json) BETWEEN 2 AND 16384");
                    table.CheckConstraint("ck_coordination_grants_lifecycle", "(state IN ('Proposed','Approved') AND finished_utc IS NULL AND stop_reason IS NULL) OR (state NOT IN ('Proposed','Approved') AND finished_utc IS NOT NULL AND stop_reason IS NOT NULL)");
                    table.CheckConstraint("ck_coordination_grants_approval", "state NOT IN ('Approved','Completed') OR approved_utc IS NOT NULL");
                    table.CheckConstraint("ck_coordination_grants_expiry", "expires_utc > created_utc");
                    table.CheckConstraint("ck_coordination_grants_stop_reason", "stop_reason IS NULL OR stop_reason IN ('Completed','OwnerStopped','Expired','HostRestart','ScopeChanged','ModelChanged','ConflictingOperation','FailedPredecessor','UncertainOutcome','BudgetExhausted','NeedsOwnerAuthority')");
                    table.CheckConstraint("ck_coordination_grants_phase", "phase IN ('Planning','SourceAndReview')");
                    table.CheckConstraint("ck_coordination_grants_state", "state IN ('Proposed','Approved','Completed','Revoked','Expired','Interrupted')");
                    table.ForeignKey(
                        name: "FK_coordination_grants_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_coordination_grants_project_id_phase_revision",
                table: "coordination_grants",
                columns: new[] { "project_id", "phase", "revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_coordination_grants_active",
                table: "coordination_grants",
                columns: new[] { "project_id", "phase" },
                unique: true,
                filter: "state IN ('Proposed','Approved')");

            migrationBuilder.CreateTable(
                name: "coordination_intents",
                columns: table => new
                {
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    binding_json = table.Column<string>(type: "TEXT", maxLength: 16384, nullable: false),
                    binding_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    row_version = table.Column<int>(type: "INTEGER", nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    finished_utc = table.Column<string>(type: "TEXT", nullable: true),
                    stop_reason = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    grant_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    job_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    operation = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    predecessor_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    result_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_coordination_intents", x => new { x.project_id, x.id });
                    table.CheckConstraint("ck_coordination_intents_row_version", "row_version >= 1");
                    table.CheckConstraint("ck_coordination_intents_binding_json_size", "length(binding_json) BETWEEN 2 AND 16384");
                    table.CheckConstraint("ck_coordination_intents_outcome", "(state = 'Reserved' AND finished_utc IS NULL AND result_sha256 IS NULL AND stop_reason IS NULL) OR (state = 'Succeeded' AND finished_utc IS NOT NULL AND result_sha256 IS NOT NULL AND stop_reason IS NULL) OR (state IN ('Failed','Interrupted','Cancelled') AND finished_utc IS NOT NULL AND result_sha256 IS NULL AND stop_reason IS NOT NULL)");
                    table.CheckConstraint("ck_coordination_intents_stop_reason", "stop_reason IS NULL OR stop_reason IN ('Completed','OwnerStopped','Expired','HostRestart','ScopeChanged','ModelChanged','ConflictingOperation','FailedPredecessor','UncertainOutcome','BudgetExhausted','NeedsOwnerAuthority')");
                    table.CheckConstraint("ck_coordination_intents_operation", "operation IN ('DraftSpecification','RecommendTechnologyStack','RecommendArchitectureStyle','DraftPlan','AdmitInitialSource','LeadReview','QaReview','PrepareLeadRepairProposal','PrepareQaRepairProposal')");
                    table.CheckConstraint("ck_coordination_intents_state", "state IN ('Reserved','Succeeded','Failed','Interrupted','Cancelled')");
                    table.ForeignKey(
                        name: "FK_coordination_intents_coordination_grants_project_id_grant_id",
                        columns: x => new { x.project_id, x.grant_id },
                        principalTable: "coordination_grants",
                        principalColumns: new[] { "project_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_coordination_intents_job_id",
                table: "coordination_intents",
                column: "job_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_coordination_intents_project_id_grant_id_operation",
                table: "coordination_intents",
                columns: new[] { "project_id", "grant_id", "operation" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_coordination_intents_project_id_grant_id_operation_predecessor_sha256",
                table: "coordination_intents",
                columns: new[] { "project_id", "grant_id", "operation", "predecessor_sha256" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_coordination_intents_reserved",
                table: "coordination_intents",
                columns: new[] { "project_id", "grant_id" },
                unique: true,
                filter: "state = 'Reserved'");

        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Never discard approved authority or coordination history on downgrade.
            migrationBuilder.Sql("CREATE TABLE ca_coordination_downgrade_guard (value INTEGER CHECK(value = 0));");
            migrationBuilder.Sql("INSERT INTO ca_coordination_downgrade_guard SELECT COUNT(*) FROM coordination_grants;");
            migrationBuilder.Sql("DROP TABLE ca_coordination_downgrade_guard;");
            migrationBuilder.DropTable(name: "coordination_intents");
            migrationBuilder.DropTable(name: "coordination_grants");
        }
    }
}
