using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V4Delegation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "delegation_policies",
                columns: table => new
                {
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    revision = table.Column<int>(type: "INTEGER", nullable: false),
                    plan_revision = table.Column<int>(type: "INTEGER", nullable: false),
                    plan_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    specification_version = table.Column<int>(type: "INTEGER", nullable: false),
                    specification_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    architecture_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    operations_json = table.Column<string>(type: "TEXT", maxLength: 400, nullable: false),
                    policy_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    approved_utc = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_delegation_policies", x => new { x.project_id, x.revision });
                    table.CheckConstraint("ck_delegation_policies_plan_revision", "plan_revision > 0");
                    table.CheckConstraint("ck_delegation_policies_revision", "revision > 0");
                    table.CheckConstraint("ck_delegation_policies_status", "status IN ('Proposed','Approved','Superseded','Revoked')");
                    table.ForeignKey(
                        name: "FK_delegation_policies_projects_project_id",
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
                name: "delegation_policies");
        }
    }
}
