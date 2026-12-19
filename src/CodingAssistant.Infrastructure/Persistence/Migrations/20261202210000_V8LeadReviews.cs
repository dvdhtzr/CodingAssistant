using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    public partial class V8LeadReviews : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "lead_reviews",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    binding_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    error_code = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    lineage_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    model_digest = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    plan_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    reports_json = table.Column<string>(type: "TEXT", maxLength: 800000, nullable: true),
                    reports_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    updated_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lead_reviews", x => x.id);
                    table.CheckConstraint("ck_lead_reviews_state", "state IN ('Running','Reviewed','Failed','Interrupted','Cancelled')");
                    table.ForeignKey(
                        name: "FK_lead_reviews_engineering_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_lead_reviews_jobs_id",
                        column: x => x.id,
                        principalTable: "jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_lead_reviews_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_lead_reviews_run_id",
                table: "lead_reviews",
                column: "run_id");

            migrationBuilder.CreateIndex(
                name: "ix_lead_reviews_project_created",
                table: "lead_reviews",
                columns: new[] { "project_id", "created_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_lead_reviews_active",
                table: "lead_reviews",
                column: "project_id",
                unique: true,
                filter: "state = 'Running'");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "lead_reviews");
        }
    }
}
