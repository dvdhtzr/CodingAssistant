using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V1ProjectsInferenceActivity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "request_id",
                table: "projects",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "actor",
                table: "activity_events",
                type: "TEXT",
                maxLength: 40,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "category",
                table: "activity_events",
                type: "TEXT",
                maxLength: 40,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "model",
                table: "activity_events",
                type: "TEXT",
                maxLength: 160,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "origin",
                table: "activity_events",
                type: "TEXT",
                maxLength: 40,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "reference_id",
                table: "activity_events",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "reference_sequence",
                table: "activity_events",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "reference_type",
                table: "activity_events",
                type: "TEXT",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_sha256",
                table: "activity_events",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "to_actor",
                table: "activity_events",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            // Data written by V0 (hand-edited; review on any regeneration):
            // projects had no request ID, and V0 activity rows used lower-case "job.<state>" kinds
            // without actor or category. Give them valid values before constraints and the unique
            // index are applied.
            migrationBuilder.Sql("UPDATE projects SET request_id = id WHERE request_id = '';");
            migrationBuilder.Sql("""
                UPDATE activity_events SET
                    actor = 'Host', category = 'System', origin = 'HostObservation',
                    reference_type = COALESCE(reference_type, 'Job'),
                    kind = CASE kind
                        WHEN 'job.queued' THEN 'JobQueued' WHEN 'job.admitted' THEN 'JobAdmitted'
                        WHEN 'job.running' THEN 'JobRunning' WHEN 'job.succeeded' THEN 'JobSucceeded'
                        WHEN 'job.failed' THEN 'JobFailed' WHEN 'job.interrupted' THEN 'JobInterrupted'
                        WHEN 'job.cancelled' THEN 'JobCancelled' ELSE kind END
                WHERE actor = '';
                """);

            migrationBuilder.CreateTable(
                name: "agent_role_models",
                columns: table => new
                {
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    role = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    updated_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_role_models", x => new { x.project_id, x.role });
                    table.CheckConstraint("ck_agent_role_models_role", "role IN ('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')");
                    table.ForeignKey(
                        name: "FK_agent_role_models_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "inference_leases",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    role = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    reference_id = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    started_utc = table.Column<string>(type: "TEXT", nullable: false),
                    finished_utc = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inference_leases", x => x.id);
                    table.CheckConstraint("ck_inference_leases_role", "role IN ('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')");
                    table.CheckConstraint("ck_inference_leases_state", "state IN ('Active','ResponseAccepted','Stopped','Cancelled','Interrupted')");
                    table.ForeignKey(
                        name: "FK_inference_leases_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_projects_request_id",
                table: "projects",
                column: "request_id",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_activity_events_actor",
                table: "activity_events",
                sql: "actor IN ('Host','HumanOwner','ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_activity_events_category",
                table: "activity_events",
                sql: "category IN ('Team','Engineering','Diagnostics','System')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_activity_events_origin",
                table: "activity_events",
                sql: "origin IN ('HostObservation','AgentProposal')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_activity_events_to_actor",
                table: "activity_events",
                sql: "to_actor IS NULL OR to_actor IN ('Host','HumanOwner','ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')");

            migrationBuilder.CreateIndex(
                name: "ix_inference_leases_project_started",
                table: "inference_leases",
                columns: new[] { "project_id", "started_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_inference_leases_state",
                table: "inference_leases",
                column: "state");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "agent_role_models");

            migrationBuilder.DropTable(
                name: "inference_leases");

            migrationBuilder.DropIndex(
                name: "ux_projects_request_id",
                table: "projects");

            migrationBuilder.DropCheckConstraint(
                name: "ck_activity_events_actor",
                table: "activity_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_activity_events_category",
                table: "activity_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_activity_events_origin",
                table: "activity_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_activity_events_to_actor",
                table: "activity_events");

            migrationBuilder.DropColumn(
                name: "request_id",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "actor",
                table: "activity_events");

            migrationBuilder.DropColumn(
                name: "category",
                table: "activity_events");

            migrationBuilder.DropColumn(
                name: "model",
                table: "activity_events");

            migrationBuilder.DropColumn(
                name: "origin",
                table: "activity_events");

            migrationBuilder.DropColumn(
                name: "reference_id",
                table: "activity_events");

            migrationBuilder.DropColumn(
                name: "reference_sequence",
                table: "activity_events");

            migrationBuilder.DropColumn(
                name: "reference_type",
                table: "activity_events");

            migrationBuilder.DropColumn(
                name: "source_sha256",
                table: "activity_events");

            migrationBuilder.DropColumn(
                name: "to_actor",
                table: "activity_events");
        }
    }
}
