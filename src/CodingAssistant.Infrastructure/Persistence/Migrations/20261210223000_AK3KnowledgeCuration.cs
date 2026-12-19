using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    public partial class AK3KnowledgeCuration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "provenance_json",
                table: "knowledge_sources",
                type: "TEXT",
                maxLength: 4096,
                nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("CREATE TABLE ca_curation_downgrade_guard (value INTEGER CHECK(value = 0));");
            migrationBuilder.Sql("INSERT INTO ca_curation_downgrade_guard SELECT COUNT(*) FROM knowledge_sources WHERE provenance_json IS NOT NULL;");
            migrationBuilder.Sql("DROP TABLE ca_curation_downgrade_guard;");
            migrationBuilder.DropColumn(name: "provenance_json", table: "knowledge_sources");
        }
    }
}
