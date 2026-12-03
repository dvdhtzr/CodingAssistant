using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V8RepairRechecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "repair_rechecks",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    cycle_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    binding_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    verdicts_json = table.Column<string>(type: "TEXT", maxLength: 200000, nullable: true),
                    verdicts_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    completed_utc = table.Column<string>(type: "TEXT", nullable: true),
                    revision = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_repair_rechecks", x => x.id);
                    table.ForeignKey(
                        name: "FK_repair_rechecks_jobs_cycle_id",
                        column: x => x.cycle_id,
                        principalTable: "jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_repair_rechecks_jobs_id",
                        column: x => x.id,
                        principalTable: "jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_repair_rechecks_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_repair_rechecks_project_created",
                table: "repair_rechecks",
                columns: new[] { "project_id", "created_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_repair_rechecks_cycle",
                table: "repair_rechecks",
                column: "cycle_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "repair_rechecks");
        }
    }
}
