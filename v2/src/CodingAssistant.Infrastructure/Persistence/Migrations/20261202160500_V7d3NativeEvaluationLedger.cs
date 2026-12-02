using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    public partial class V7d3NativeEvaluationLedger : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "native_evaluation_reviews",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    request_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    identity_json = table.Column<string>(type: "TEXT", maxLength: 8192, nullable: false),
                    identity_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    updated_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_native_evaluation_reviews", x => x.id);
                    table.CheckConstraint("ck_native_evaluation_reviews_identity_json", "length(identity_json) BETWEEN 2 AND 8192");
                    table.CheckConstraint("ck_native_evaluation_reviews_state", "state IN ('Previewed','Reviewed','Cancelled','Interrupted')");
                    table.ForeignKey(
                        name: "FK_native_evaluation_reviews_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_native_evaluation_reviews_engineering_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_native_evaluation_reviews_request_id",
                table: "native_evaluation_reviews",
                column: "request_id",
                unique: true);
            migrationBuilder.CreateIndex(
                name: "IX_native_evaluation_reviews_identity_sha256",
                table: "native_evaluation_reviews",
                column: "identity_sha256",
                unique: true);
            migrationBuilder.CreateIndex(
                name: "IX_native_evaluation_reviews_project_id",
                table: "native_evaluation_reviews",
                column: "project_id");
            migrationBuilder.CreateIndex(
                name: "IX_native_evaluation_reviews_run_id",
                table: "native_evaluation_reviews",
                column: "run_id");

            migrationBuilder.CreateTable(
                name: "native_execution_proposals",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    review_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    request_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    identity_json = table.Column<string>(type: "TEXT", maxLength: 8192, nullable: false),
                    authorization_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    updated_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_native_execution_proposals", x => x.id);
                    table.CheckConstraint("ck_native_execution_proposals_identity_json", "length(identity_json) BETWEEN 2 AND 8192");
                    table.CheckConstraint("ck_native_execution_proposals_state", "state IN ('Proposed','Revoked','Interrupted')");
                    table.ForeignKey(
                        name: "FK_native_execution_proposals_native_evaluation_reviews_review_id",
                        column: x => x.review_id,
                        principalTable: "native_evaluation_reviews",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_native_execution_proposals_request_id",
                table: "native_execution_proposals",
                column: "request_id",
                unique: true);
            migrationBuilder.CreateIndex(
                name: "IX_native_execution_proposals_review_id",
                table: "native_execution_proposals",
                column: "review_id",
                unique: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "native_execution_proposals");
            migrationBuilder.DropTable(name: "native_evaluation_reviews");
        }
    }
}
