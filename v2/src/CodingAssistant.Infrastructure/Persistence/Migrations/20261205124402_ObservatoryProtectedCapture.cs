using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ObservatoryProtectedCapture : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "observatory_protected_captures",
                columns: table => new
                {
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    invocation_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    round = table.Column<int>(type: "INTEGER", nullable: false),
                    consultation_ordinal = table.Column<int>(type: "INTEGER", nullable: true),
                    policy_revision = table.Column<long>(type: "INTEGER", nullable: false),
                    level = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    classification = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    expires_utc = table.Column<string>(type: "TEXT", nullable: false),
                    redacted = table.Column<bool>(type: "INTEGER", nullable: false),
                    truncated = table.Column<bool>(type: "INTEGER", nullable: false),
                    plaintext_bytes = table.Column<int>(type: "INTEGER", nullable: false),
                    schema_version = table.Column<int>(type: "INTEGER", nullable: false),
                    nonce = table.Column<byte[]>(type: "BLOB", nullable: false),
                    ciphertext = table.Column<byte[]>(type: "BLOB", nullable: false),
                    tag = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_observatory_protected_captures", x => new { x.project_id, x.id });
                    table.CheckConstraint("ck_observatory_capture_envelope", "plaintext_bytes BETWEEN 1 AND 2097152 AND length(ciphertext) = plaintext_bytes AND length(nonce) = 12 AND length(tag) = 16");
                    table.CheckConstraint("ck_observatory_capture_expiry", "expires_utc > created_utc");
                    table.CheckConstraint("ck_observatory_capture_protocol", "classification NOT IN ('ProviderRequest','ProviderResponse') OR level = 'FullProtocol'");
                    table.CheckConstraint("ck_observatory_capture_revision", "policy_revision > 0 AND level <> 'Operational'");
                    table.CheckConstraint("ck_observatory_capture_round", "round BETWEEN 1 AND 5");
                    table.CheckConstraint("ck_observatory_capture_schema", "schema_version = 1");
                    table.CheckConstraint("ck_observatory_capture_tool", "(classification IN ('AtlasArguments','AtlasResult') AND consultation_ordinal IS NOT NULL AND consultation_ordinal BETWEEN 1 AND 2) OR (classification NOT IN ('AtlasArguments','AtlasResult') AND consultation_ordinal IS NULL)");
                    table.CheckConstraint("ck_observatory_protected_captures_classification", "classification IN ('Instructions','Context','Response','AtlasArguments','AtlasResult','ProviderRequest','ProviderResponse')");
                    table.CheckConstraint("ck_observatory_protected_captures_level", "level IN ('Operational','Detailed','FullProtocol')");
                    table.ForeignKey(
                        name: "FK_observatory_protected_captures_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "observatory_recording_policies",
                columns: table => new
                {
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    revision = table.Column<long>(type: "INTEGER", nullable: false),
                    level = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_observatory_recording_policies", x => x.project_id);
                    table.CheckConstraint("ck_observatory_policy_revision", "revision > 0");
                    table.CheckConstraint("ck_observatory_recording_policies_level", "level IN ('Operational','Detailed','FullProtocol')");
                    table.ForeignKey(
                        name: "FK_observatory_recording_policies_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_observatory_capture_expiry",
                table: "observatory_protected_captures",
                column: "expires_utc");

            migrationBuilder.CreateIndex(
                name: "ix_observatory_capture_invocation",
                table: "observatory_protected_captures",
                columns: new[] { "project_id", "invocation_id", "round" });

            migrationBuilder.CreateIndex(
                name: "ux_observatory_capture_nonce",
                table: "observatory_protected_captures",
                column: "nonce",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "observatory_protected_captures");

            migrationBuilder.DropTable(
                name: "observatory_recording_policies");
        }
    }
}
