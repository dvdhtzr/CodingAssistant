using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    public partial class V8RepairProposals : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "repair_proposals",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    review_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    revision = table.Column<int>(type: "INTEGER", nullable: false),
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    snapshot_json = table.Column<string>(type: "TEXT", maxLength: 800000, nullable: false),
                    snapshot_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    triage_json = table.Column<string>(type: "TEXT", maxLength: 400000, nullable: false),
                    triage_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_repair_proposals", x => x.id);
                    table.CheckConstraint("ck_repair_proposals_revision", "revision >= 0");
                    table.ForeignKey(
                        name: "FK_repair_proposals_engineering_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_repair_proposals_lead_reviews_review_id",
                        column: x => x.review_id,
                        principalTable: "lead_reviews",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_repair_proposals_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_repair_proposals_run_id",
                table: "repair_proposals",
                column: "run_id");

            migrationBuilder.CreateIndex(
                name: "ux_repair_proposals_review",
                table: "repair_proposals",
                column: "review_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_repair_proposals_project_created",
                table: "repair_proposals",
                columns: new[] { "project_id", "created_utc" });
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "repair_proposals");
        }
    }
}
