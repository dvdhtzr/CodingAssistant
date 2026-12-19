using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V5cAtlasImports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "atlas_imports",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    owner = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    repo = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    commit_sha = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    source_revision = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    coverage = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    file_count = table.Column<int>(type: "INTEGER", nullable: false),
                    excluded_files = table.Column<int>(type: "INTEGER", nullable: false),
                    graph_json = table.Column<string>(type: "TEXT", maxLength: 12582912, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_atlas_imports", x => x.id);
                    table.ForeignKey(
                        name: "FK_atlas_imports_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "atlas_import_files",
                columns: table => new
                {
                    import_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    path = table.Column<string>(type: "TEXT", maxLength: 240, nullable: false, collation: "NOCASE"),
                    sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    content = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_atlas_import_files", x => new { x.import_id, x.path });
                    table.ForeignKey(
                        name: "FK_atlas_import_files_atlas_imports_import_id",
                        column: x => x.import_id,
                        principalTable: "atlas_imports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_atlas_imports_project_id_created_utc",
                table: "atlas_imports",
                columns: new[] { "project_id", "created_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_atlas_imports_project_id_owner_repo_commit_sha",
                table: "atlas_imports",
                columns: new[] { "project_id", "owner", "repo", "commit_sha" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "atlas_import_files");

            migrationBuilder.DropTable(
                name: "atlas_imports");
        }
    }
}
