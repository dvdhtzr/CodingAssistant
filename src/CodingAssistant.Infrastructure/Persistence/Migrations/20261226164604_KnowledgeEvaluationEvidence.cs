using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class KnowledgeEvaluationEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "knowledge_evaluation_reports",
                columns: table => new
                {
                    report_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    corpus_id = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    corpus_revision = table.Column<int>(type: "INTEGER", nullable: false),
                    corpus_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    report_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    scores_json = table.Column<string>(type: "TEXT", nullable: false),
                    recorded_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_knowledge_evaluation_reports", x => x.report_id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_knowledge_evaluation_corpus",
                table: "knowledge_evaluation_reports",
                columns: new[] { "corpus_id", "corpus_revision" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "knowledge_evaluation_reports");
        }
    }
}
