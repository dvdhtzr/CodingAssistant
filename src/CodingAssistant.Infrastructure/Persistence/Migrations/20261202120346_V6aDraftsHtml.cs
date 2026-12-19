using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V6aDraftsHtml : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "html_artifacts",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    html = table.Column<string>(type: "TEXT", maxLength: 8001, nullable: false),
                    sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_html_artifacts", x => x.id);
                    table.ForeignKey(
                        name: "FK_html_artifacts_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "project_drafts",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    specification_version = table.Column<int>(type: "INTEGER", nullable: false),
                    specification_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    phase = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    error_code = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    architecture_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    job_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    updated_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_drafts", x => x.id);
                    table.CheckConstraint("ck_project_drafts_status", "status IN ('Running','Generated','Failed','Interrupted')");
                    table.ForeignKey(
                        name: "FK_project_drafts_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "project_draft_events",
                columns: table => new
                {
                    draft_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    kind = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    detail = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_draft_events", x => new { x.draft_id, x.sequence });
                    table.CheckConstraint("ck_project_draft_events_sequence", "sequence > 0");
                    table.ForeignKey(
                        name: "FK_project_draft_events_project_drafts_draft_id",
                        column: x => x.draft_id,
                        principalTable: "project_drafts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "project_draft_files",
                columns: table => new
                {
                    draft_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    path = table.Column<string>(type: "TEXT", maxLength: 140, nullable: false, collation: "NOCASE"),
                    purpose = table.Column<string>(type: "TEXT", maxLength: 240, nullable: false),
                    content = table.Column<string>(type: "TEXT", maxLength: 16001, nullable: false),
                    sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_draft_files", x => new { x.draft_id, x.path });
                    table.ForeignKey(
                        name: "FK_project_draft_files_project_drafts_draft_id",
                        column: x => x.draft_id,
                        principalTable: "project_drafts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_html_artifacts_project_id_created_utc",
                table: "html_artifacts",
                columns: new[] { "project_id", "created_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_project_drafts_active",
                table: "project_drafts",
                column: "project_id",
                unique: true,
                filter: "status = 'Running'");

            migrationBuilder.CreateIndex(
                name: "ix_project_drafts_recent",
                table: "project_drafts",
                columns: new[] { "project_id", "created_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "html_artifacts");

            migrationBuilder.DropTable(
                name: "project_draft_events");

            migrationBuilder.DropTable(
                name: "project_draft_files");

            migrationBuilder.DropTable(
                name: "project_drafts");
        }
    }
}
