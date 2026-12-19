using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V3Planning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "architecture_decisions",
                columns: table => new
                {
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    topic = table.Column<string>(type: "TEXT", maxLength: 48, nullable: false),
                    revision = table.Column<int>(type: "INTEGER", nullable: false),
                    specification_version = table.Column<int>(type: "INTEGER", nullable: false),
                    specification_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    recommended_option_id = table.Column<string>(type: "TEXT", maxLength: 48, nullable: false),
                    rationale = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    options_json = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: false),
                    proposal_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    selected_option_id = table.Column<string>(type: "TEXT", maxLength: 48, nullable: true),
                    proposed_utc = table.Column<string>(type: "TEXT", nullable: false),
                    reviewed_utc = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_architecture_decisions", x => new { x.project_id, x.topic, x.revision });
                    table.CheckConstraint("ck_architecture_decisions_revision", "revision > 0");
                    table.CheckConstraint("ck_architecture_decisions_specification_version", "specification_version > 0");
                    table.CheckConstraint("ck_architecture_decisions_status", "status IN ('Proposed','Approved','Deferred','Superseded')");
                    table.ForeignKey(
                        name: "FK_architecture_decisions_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "implementation_plans",
                columns: table => new
                {
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    revision = table.Column<int>(type: "INTEGER", nullable: false),
                    specification_version = table.Column<int>(type: "INTEGER", nullable: false),
                    specification_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    architecture_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    outline_json = table.Column<string>(type: "TEXT", maxLength: 32000, nullable: false),
                    plan_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    approved_utc = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_implementation_plans", x => new { x.project_id, x.revision });
                    table.CheckConstraint("ck_implementation_plans_revision", "revision > 0");
                    table.CheckConstraint("ck_implementation_plans_specification_version", "specification_version > 0");
                    table.CheckConstraint("ck_implementation_plans_status", "status IN ('Proposed','Approved','Superseded')");
                    table.ForeignKey(
                        name: "FK_implementation_plans_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "architecture_decisions");

            migrationBuilder.DropTable(
                name: "implementation_plans");
        }
    }
}
