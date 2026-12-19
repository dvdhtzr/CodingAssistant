using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ObservatoryCaptureMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "observatory_capture_metadata",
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
                    content_expires_utc = table.Column<string>(type: "TEXT", nullable: false),
                    expires_utc = table.Column<string>(type: "TEXT", nullable: false),
                    redacted = table.Column<bool>(type: "INTEGER", nullable: false),
                    truncated = table.Column<bool>(type: "INTEGER", nullable: false),
                    plaintext_bytes = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_observatory_capture_metadata", x => new { x.project_id, x.id });
                    table.CheckConstraint("ck_observatory_capture_metadata_classification", "classification IN ('Instructions','Context','Response','AtlasArguments','AtlasResult','ProviderRequest','ProviderResponse')");
                    table.CheckConstraint("ck_observatory_capture_metadata_level", "level IN ('Operational','Detailed','FullProtocol')");
                    table.CheckConstraint("ck_observatory_metadata_expiry", "expires_utc > content_expires_utc AND content_expires_utc > created_utc");
                    table.CheckConstraint("ck_observatory_metadata_protocol", "classification NOT IN ('ProviderRequest','ProviderResponse') OR level = 'FullProtocol'");
                    table.CheckConstraint("ck_observatory_metadata_revision", "policy_revision > 0 AND level <> 'Operational'");
                    table.CheckConstraint("ck_observatory_metadata_round", "round BETWEEN 1 AND 5");
                    table.CheckConstraint("ck_observatory_metadata_size", "plaintext_bytes BETWEEN 1 AND 2097152");
                    table.CheckConstraint("ck_observatory_metadata_tool", "(classification IN ('AtlasArguments','AtlasResult') AND consultation_ordinal IS NOT NULL AND consultation_ordinal BETWEEN 1 AND 2) OR (classification NOT IN ('AtlasArguments','AtlasResult') AND consultation_ordinal IS NULL)");
                    table.ForeignKey(
                        name: "FK_observatory_capture_metadata_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_observatory_metadata_expiry",
                table: "observatory_capture_metadata",
                column: "expires_utc");

            migrationBuilder.CreateIndex(
                name: "ix_observatory_metadata_invocation",
                table: "observatory_capture_metadata",
                columns: new[] { "project_id", "invocation_id", "round" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "observatory_capture_metadata");
        }
    }
}
