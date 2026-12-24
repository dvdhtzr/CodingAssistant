using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProjectChanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "project_changes",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    import_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    source_revision = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    request = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    model_digest = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    error_code = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    job_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    summary = table.Column<string>(type: "TEXT", maxLength: 600, nullable: true),
                    edits_json = table.Column<string>(type: "TEXT", nullable: false),
                    patch = table.Column<string>(type: "TEXT", nullable: true),
                    patch_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    updated_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_changes", x => x.id);
                    table.CheckConstraint("ck_project_changes_status", "status IN ('Running','Proposed','Failed','Interrupted')");
                    table.ForeignKey(
                        name: "FK_project_changes_atlas_imports_import_id",
                        column: x => x.import_id,
                        principalTable: "atlas_imports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_project_changes_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_project_changes_active",
                table: "project_changes",
                column: "project_id",
                unique: true,
                filter: "status = 'Running'");

            migrationBuilder.CreateIndex(
                name: "ix_project_changes_recent",
                table: "project_changes",
                columns: new[] { "import_id", "created_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_changes");
        }
    }
}
