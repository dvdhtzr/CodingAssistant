using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    public partial class V7d4NativeDispatchObligations : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "native_dispatch_obligations",
                columns: table => new
                {
                    admission_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    archive_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    attempt_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    authorization_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    candidate_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    consent_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    descriptor_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    engine_id = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    historical_binding_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    historical_evidence_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    identity_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    image_id = table.Column<string>(type: "TEXT", maxLength: 71, nullable: false),
                    job_name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    policy_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    proposal_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    transport_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    updated_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_native_dispatch_obligations", x => x.attempt_id);
                    table.CheckConstraint("ck_native_dispatch_obligations_job", "job_name = ('Local\\CodingAssistant-Pilot-' || attempt_id)");
                    table.CheckConstraint("ck_native_dispatch_obligations_state", "state IN ('PossibleLaunch','Interrupted')");
                    table.ForeignKey(
                        name: "FK_native_dispatch_obligations_native_pilot_attempts_attempt_id",
                        column: x => x.attempt_id,
                        principalTable: "native_pilot_attempts",
                        principalColumn: "attempt_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_native_dispatch_obligations_admission_id",
                table: "native_dispatch_obligations",
                column: "admission_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_native_dispatch_obligations_identity_sha256",
                table: "native_dispatch_obligations",
                column: "identity_sha256",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_native_dispatch_obligations_job_name",
                table: "native_dispatch_obligations",
                column: "job_name",
                unique: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "native_dispatch_obligations");
        }
    }
}
