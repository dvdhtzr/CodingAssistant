using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V8ExactChildCoordination : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_collaboration_sessions_state",
                table: "collaboration_sessions");

            migrationBuilder.CreateTable(
                name: "lineage_coordination_epochs",
                columns: table => new
                {
                    authorization_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    admission = table.Column<int>(type: "INTEGER", nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    previous_session_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    child_session_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    receipt_json = table.Column<string>(type: "TEXT", maxLength: 8192, nullable: false),
                    receipt_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lineage_coordination_epochs", x => new { x.authorization_id, x.admission });
                    table.CheckConstraint("ck_lineage_epoch_admission", "admission >= 1 AND admission <= 8");
                    table.CheckConstraint("ck_lineage_epoch_size", "length(receipt_json) <= 8192");
                    table.ForeignKey(
                        name: "FK_lineage_coordination_epochs_collaboration_sessions_child_session_id",
                        column: x => x.child_session_id,
                        principalTable: "collaboration_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_lineage_coordination_epochs_collaboration_sessions_previous_session_id",
                        column: x => x.previous_session_id,
                        principalTable: "collaboration_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_lineage_coordination_epochs_lineage_repair_authorizations_authorization_id",
                        column: x => x.authorization_id,
                        principalTable: "lineage_repair_authorizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_collaboration_sessions_state",
                table: "collaboration_sessions",
                sql: "state IN ('AwaitingDecision','Interrupted','Cancelled','Continued')");

            migrationBuilder.CreateIndex(
                name: "IX_lineage_coordination_epochs_child_session_id",
                table: "lineage_coordination_epochs",
                column: "child_session_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_lineage_coordination_epochs_previous_session_id",
                table: "lineage_coordination_epochs",
                column: "previous_session_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_lineage_coordination_epochs_project_id",
                table: "lineage_coordination_epochs",
                column: "project_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "lineage_coordination_epochs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_collaboration_sessions_state",
                table: "collaboration_sessions");

            migrationBuilder.AddCheckConstraint(
                name: "ck_collaboration_sessions_state",
                table: "collaboration_sessions",
                sql: "state IN ('AwaitingDecision','Interrupted','Cancelled')");
        }
    }
}
