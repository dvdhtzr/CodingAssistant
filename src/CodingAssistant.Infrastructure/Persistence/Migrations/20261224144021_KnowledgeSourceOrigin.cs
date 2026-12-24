using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class KnowledgeSourceOrigin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // No backfill: the column only separates the documentation allowance from the owner's own
            // sixteen, and no row can be documentation yet, because this is the first path that produces
            // that origin and reading a host has never been enabled. A row left NULL counts, as before,
            // against the allowance for sources the owner wrote.
            migrationBuilder.AddColumn<string>(
                name: "origin",
                table: "knowledge_sources",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_knowledge_sources_origin",
                table: "knowledge_sources",
                sql: "origin IS NULL OR origin IN ('AuthoritativeDocumentation','ProjectReference','InstitutionalLearning')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_knowledge_sources_origin",
                table: "knowledge_sources");

            migrationBuilder.DropColumn(
                name: "origin",
                table: "knowledge_sources");
        }
    }
}
