using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    public partial class AK2McpCapabilityGrants : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "mcp_capability_grants",
                columns: table => new
                {
                    approval_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    approved_utc = table.Column<string>(type: "TEXT", nullable: false),
                    argument_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    continuation_lease_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    continuation_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    finished_utc = table.Column<string>(type: "TEXT", nullable: true),
                    grant_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    invocation_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    invocation_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    model_digest = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    port = table.Column<int>(type: "INTEGER", nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    result_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    revision = table.Column<int>(type: "INTEGER", nullable: false),
                    revoked_utc = table.Column<string>(type: "TEXT", nullable: true),
                    selection_lease_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    selection_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    state = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mcp_capability_grants", x => new { x.project_id, x.grant_id });
                    table.CheckConstraint("ck_mcp_capability_grants_state", "state IN ('Approved','Selecting','Dispatched','Returned','Completed','Failed','Interrupted')");
                    table.ForeignKey(
                        name: "FK_mcp_capability_grants_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_mcp_capability_grants_project_id_invocation_id",
                table: "mcp_capability_grants",
                columns: new[] { "project_id", "invocation_id" },
                unique: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("CREATE TABLE ca_mcp_downgrade_guard (value INTEGER CHECK(value = 0));");
            migrationBuilder.Sql("INSERT INTO ca_mcp_downgrade_guard SELECT COUNT(*) FROM mcp_capability_grants;");
            migrationBuilder.Sql("DROP TABLE ca_mcp_downgrade_guard;");
            migrationBuilder.DropTable(name: "mcp_capability_grants");
        }
    }
}
