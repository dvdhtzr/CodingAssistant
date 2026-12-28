using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class KnowledgeEvaluationPairPlan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "knowledge_evaluation_pair_plans",
                columns: table => new
                {
                    plan_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    corpus_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    corpus_revision = table.Column<int>(type: "INTEGER", nullable: false),
                    model_digest = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    task = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    character_budget = table.Column<int>(type: "INTEGER", nullable: false),
                    case_ids_json = table.Column<string>(type: "TEXT", nullable: false),
                    plan_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    approved_utc = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_knowledge_evaluation_pair_plans", x => x.plan_id);
                });

            migrationBuilder.CreateIndex(
                name: "ux_knowledge_pair_plan_sha256",
                table: "knowledge_evaluation_pair_plans",
                column: "plan_sha256",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "knowledge_evaluation_pair_plans");
        }
    }
}
