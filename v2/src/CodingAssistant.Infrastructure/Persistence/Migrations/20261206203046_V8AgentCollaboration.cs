using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V8AgentCollaboration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "collaboration_sessions",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    plan_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    lineage_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    policy_revision = table.Column<int>(type: "INTEGER", nullable: false),
                    policy_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    binding_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    revision = table.Column<int>(type: "INTEGER", nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    updated_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_collaboration_sessions", x => x.id);
                    table.CheckConstraint("ck_collaboration_sessions_policy_revision", "policy_revision >= 1");
                    table.CheckConstraint("ck_collaboration_sessions_revision", "revision >= 1");
                    table.CheckConstraint("ck_collaboration_sessions_state", "state IN ('AwaitingDecision','Interrupted','Cancelled')");
                    table.ForeignKey(
                        name: "FK_collaboration_sessions_engineering_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_collaboration_sessions_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "agent_communications",
                columns: table => new
                {
                    sequence = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    message_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    session_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    session_revision = table.Column<int>(type: "INTEGER", nullable: false),
                    lease_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    assignment_sequence = table.Column<long>(type: "INTEGER", nullable: false),
                    source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    from_agent = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    to_agent = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    depth = table.Column<int>(type: "INTEGER", nullable: false),
                    proposal_json = table.Column<string>(type: "TEXT", maxLength: 16384, nullable: false),
                    proposal_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_communications", x => x.sequence);
                    table.CheckConstraint("ck_agent_communications_assignment", "assignment_sequence >= 1");
                    table.CheckConstraint("ck_agent_communications_depth", "depth >= 0 AND depth <= 8");
                    table.CheckConstraint("ck_agent_communications_from_agent", "from_agent IN ('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')");
                    table.CheckConstraint("ck_agent_communications_proposal_size", "length(proposal_json) <= 16384");
                    table.CheckConstraint("ck_agent_communications_revision", "session_revision >= 1");
                    table.CheckConstraint("ck_agent_communications_to_agent", "to_agent IN ('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')");
                    table.ForeignKey(
                        name: "FK_agent_communications_collaboration_sessions_session_id",
                        column: x => x.session_id,
                        principalTable: "collaboration_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_agent_communications_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_agent_communications_lease_id",
                table: "agent_communications",
                column: "lease_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_agent_communications_project_id_assignment_sequence_source_sha256",
                table: "agent_communications",
                columns: new[] { "project_id", "assignment_sequence", "source_sha256" });

            migrationBuilder.CreateIndex(
                name: "IX_agent_communications_project_id_message_id",
                table: "agent_communications",
                columns: new[] { "project_id", "message_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_agent_communications_project_id_sequence",
                table: "agent_communications",
                columns: new[] { "project_id", "sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_agent_communications_session_id",
                table: "agent_communications",
                column: "session_id");

            migrationBuilder.CreateIndex(
                name: "IX_collaboration_sessions_project_id_created_utc",
                table: "collaboration_sessions",
                columns: new[] { "project_id", "created_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_collaboration_sessions_run_id",
                table: "collaboration_sessions",
                column: "run_id");

            migrationBuilder.CreateIndex(
                name: "ux_collaboration_sessions_active",
                table: "collaboration_sessions",
                column: "project_id",
                unique: true,
                filter: "state = 'AwaitingDecision'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "agent_communications");

            migrationBuilder.DropTable(
                name: "collaboration_sessions");
        }
    }
}
