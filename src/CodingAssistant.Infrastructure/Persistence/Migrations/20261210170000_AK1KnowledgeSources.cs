using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    public partial class AK1KnowledgeSources : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "knowledge_sources",
                columns: table => new
                {
                    approval_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    approved_utc = table.Column<string>(type: "TEXT", nullable: false),
                    index_finished_utc = table.Column<string>(type: "TEXT", nullable: true),
                    index_json = table.Column<string>(type: "TEXT", nullable: true),
                    index_request_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    index_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    index_started_utc = table.Column<string>(type: "TEXT", nullable: true),
                    index_state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    model_digest = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    previous_approval_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    revision = table.Column<int>(type: "INTEGER", nullable: false),
                    revoked_utc = table.Column<string>(type: "TEXT", nullable: true),
                    source_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    superseded_utc = table.Column<string>(type: "TEXT", nullable: true),
                    content = table.Column<string>(type: "TEXT", maxLength: 8192, nullable: false),
                    title = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_knowledge_sources", x => new { x.project_id, x.source_id, x.version });
                    table.CheckConstraint("ck_knowledge_sources_index_state", "index_state IN ('None','Indexing','Published','Failed','Interrupted')");
                    table.ForeignKey(
                        name: "FK_knowledge_sources_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_knowledge_sources_project_id_source_id",
                table: "knowledge_sources",
                columns: new[] { "project_id", "source_id" },
                unique: true,
                filter: "superseded_utc IS NULL");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Never silently discard owner approvals or indexed-source provenance.
            migrationBuilder.Sql("CREATE TABLE ca_knowledge_downgrade_guard (value INTEGER CHECK(value = 0));");
            migrationBuilder.Sql("INSERT INTO ca_knowledge_downgrade_guard SELECT COUNT(*) FROM knowledge_sources;");
            migrationBuilder.Sql("DROP TABLE ca_knowledge_downgrade_guard;");
            migrationBuilder.DropTable(name: "knowledge_sources");
        }
    }
}
