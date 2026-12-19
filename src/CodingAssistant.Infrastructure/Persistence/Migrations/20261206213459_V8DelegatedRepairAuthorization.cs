using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V8DelegatedRepairAuthorization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "delegated_repair_authorizations",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    session_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    session_revision = table.Column<int>(type: "INTEGER", nullable: false),
                    binding_json = table.Column<string>(type: "TEXT", maxLength: 8192, nullable: false),
                    binding_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    revision = table.Column<int>(type: "INTEGER", nullable: false),
                    consumed_job_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    admission_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    approved_utc = table.Column<string>(type: "TEXT", nullable: false),
                    consumed_utc = table.Column<string>(type: "TEXT", nullable: true),
                    revoked_utc = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_delegated_repair_authorizations", x => x.id);
                    table.CheckConstraint("ck_delegated_repair_binding", "length(binding_json) <= 8192");
                    table.CheckConstraint("ck_delegated_repair_consumption", "(consumed_job_id IS NULL AND consumed_utc IS NULL AND admission_sha256 IS NULL) OR (consumed_job_id IS NOT NULL AND consumed_utc IS NOT NULL AND admission_sha256 IS NOT NULL)");
                    table.CheckConstraint("ck_delegated_repair_revision", "revision >= 1 AND revision <= 3 AND session_revision >= 1");
                    table.ForeignKey(
                        name: "FK_delegated_repair_authorizations_collaboration_sessions_session_id",
                        column: x => x.session_id,
                        principalTable: "collaboration_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_delegated_repair_authorizations_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_delegated_repair_authorizations_consumed_job_id",
                table: "delegated_repair_authorizations",
                column: "consumed_job_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_delegated_repair_authorizations_project_id_session_id_approved_utc",
                table: "delegated_repair_authorizations",
                columns: new[] { "project_id", "session_id", "approved_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_delegated_repair_authorizations_session_id_session_revision",
                table: "delegated_repair_authorizations",
                columns: new[] { "session_id", "session_revision" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "delegated_repair_authorizations");
        }
    }
}
