using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    public partial class V7a2M1Intents : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "m1_control_plans",
                columns: table => new
                {
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    version = table.Column<int>(type: "INTEGER", nullable: false),
                    summary = table.Column<string>(type: "TEXT", maxLength: 1500, nullable: false),
                    plan_hash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    approved_utc = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_m1_control_plans", x => new { x.project_id, x.version });
                    table.CheckConstraint("ck_m1_control_plans_version", "version > 0");
                    table.CheckConstraint("ck_m1_control_plans_status", "status IN ('Pending','Approved','Superseded')");
                    table.ForeignKey(
                        name: "FK_m1_control_plans_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "m1_run_intents",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    plan_version = table.Column<int>(type: "INTEGER", nullable: false),
                    plan_hash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    request_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    execution_hash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    execution_json = table.Column<string>(type: "TEXT", maxLength: 12000, nullable: true),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    updated_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_m1_run_intents", x => x.id);
                    table.CheckConstraint("ck_m1_run_intents_version", "plan_version > 0");
                    table.CheckConstraint("ck_m1_run_intents_preview", "(execution_hash IS NULL) = (execution_json IS NULL)");
                    table.CheckConstraint("ck_m1_run_intents_state", "state IN ('AwaitingExecutionAuthorization','Previewed','Authorized','Starting','Running','Cancelling','Succeeded','Failed','Cancelled','RecoveryBlocked','Interrupted')");
                    table.ForeignKey(
                        name: "FK_m1_run_intents_m1_control_plans_project_id_plan_version",
                        columns: x => new { x.project_id, x.plan_version },
                        principalTable: "m1_control_plans",
                        principalColumns: new[] { "project_id", "version" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "m1_run_events",
                columns: table => new
                {
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    sequence = table.Column<long>(type: "INTEGER", nullable: false),
                    kind = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_m1_run_events", x => new { x.run_id, x.sequence });
                    table.CheckConstraint("ck_m1_run_events_sequence", "sequence > 0");
                    table.CheckConstraint("ck_m1_run_events_state", "state IN ('AwaitingExecutionAuthorization','Previewed','Authorized','Starting','Running','Cancelling','Succeeded','Failed','Cancelled','RecoveryBlocked','Interrupted')");
                    table.ForeignKey(
                        name: "FK_m1_run_events_m1_run_intents_run_id",
                        column: x => x.run_id,
                        principalTable: "m1_run_intents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_m1_run_intents_request_id",
                table: "m1_run_intents",
                column: "request_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_m1_run_intents_recent",
                table: "m1_run_intents",
                columns: new[] { "project_id", "created_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_m1_run_intents_project_id_plan_version",
                table: "m1_run_intents",
                columns: new[] { "project_id", "plan_version" });
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "m1_run_events");
            migrationBuilder.DropTable(name: "m1_run_intents");
            migrationBuilder.DropTable(name: "m1_control_plans");
        }
    }
}
