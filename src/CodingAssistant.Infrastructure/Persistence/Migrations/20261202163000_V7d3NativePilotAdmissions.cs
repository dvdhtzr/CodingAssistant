using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    public partial class V7d3NativePilotAdmissions : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "native_pilot_attempts",
                columns: table => new
                {
                    attempt_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    historical = table.Column<bool>(type: "INTEGER", nullable: false),
                    cleanup_pending = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_native_pilot_attempts", x => x.attempt_id);
                    table.CheckConstraint("ck_native_pilot_attempts_flags", "historical IN (0,1) AND cleanup_pending IN (0,1)");
                    table.CheckConstraint("ck_native_pilot_attempts_historical", "historical = 0 OR cleanup_pending = 0");
                });

            migrationBuilder.CreateTable(
                name: "native_pilot_admissions",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    proposal_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    request_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    attempt_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    consent_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    descriptor_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    transport_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    transport_json = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: false),
                    historical_binding_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    historical_evidence_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    updated_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_native_pilot_admissions", x => x.id);
                    table.CheckConstraint("ck_native_pilot_admissions_transport_json", "length(transport_json) BETWEEN 2 AND 16000");
                    table.CheckConstraint("ck_native_pilot_admissions_state", "state IN ('Prepared','Revoked','Interrupted')");
                    table.ForeignKey(
                        name: "FK_native_pilot_admissions_native_execution_proposals_proposal_id",
                        column: x => x.proposal_id,
                        principalTable: "native_execution_proposals",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_native_pilot_admissions_native_pilot_attempts_attempt_id",
                        column: x => x.attempt_id,
                        principalTable: "native_pilot_attempts",
                        principalColumn: "attempt_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_native_pilot_admissions_proposal_id",
                table: "native_pilot_admissions",
                column: "proposal_id",
                unique: true);
            migrationBuilder.CreateIndex(
                name: "IX_native_pilot_admissions_request_id",
                table: "native_pilot_admissions",
                column: "request_id",
                unique: true);
            migrationBuilder.CreateIndex(
                name: "IX_native_pilot_admissions_attempt_id",
                table: "native_pilot_admissions",
                column: "attempt_id",
                unique: true);
            migrationBuilder.CreateIndex(
                name: "IX_native_pilot_admissions_consent_sha256",
                table: "native_pilot_admissions",
                column: "consent_sha256",
                unique: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "native_pilot_admissions");
            migrationBuilder.DropTable(name: "native_pilot_attempts");
        }
    }
}
