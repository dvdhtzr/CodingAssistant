using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V8LineageRepairAuthorization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "lineage_repair_authorizations",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    root_session_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    root_session_revision = table.Column<int>(type: "INTEGER", nullable: false),
                    approval_json = table.Column<string>(type: "TEXT", maxLength: 65536, nullable: false),
                    approval_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    admissions_json = table.Column<string>(type: "TEXT", maxLength: 8192, nullable: false),
                    admissions_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    revision = table.Column<int>(type: "INTEGER", nullable: false),
                    approved_utc = table.Column<string>(type: "TEXT", nullable: false),
                    revoked_utc = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lineage_repair_authorizations", x => x.id);
                    table.CheckConstraint("ck_lineage_repair_revision", "revision >= 1 AND revision <= 10 AND root_session_revision >= 1");
                    table.CheckConstraint("ck_lineage_repair_size", "length(approval_json) <= 65536 AND length(admissions_json) <= 8192");
                    table.ForeignKey(
                        name: "FK_lineage_repair_authorizations_collaboration_sessions_root_session_id",
                        column: x => x.root_session_id,
                        principalTable: "collaboration_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_lineage_repair_authorizations_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_lineage_repair_authorizations_project_id_approved_utc",
                table: "lineage_repair_authorizations",
                columns: new[] { "project_id", "approved_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_lineage_repair_authorizations_root_session_id_root_session_revision",
                table: "lineage_repair_authorizations",
                columns: new[] { "root_session_id", "root_session_revision" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "lineage_repair_authorizations");
        }
    }
}
