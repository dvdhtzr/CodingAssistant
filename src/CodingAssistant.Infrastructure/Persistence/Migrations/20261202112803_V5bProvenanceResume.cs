using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V5bProvenanceResume : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "model_digest",
                table: "inference_leases",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "response_sha256",
                table: "inference_leases",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "engineering_source_inheritance",
                columns: table => new
                {
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    parent_run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    kind = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engineering_source_inheritance", x => x.run_id);
                    table.CheckConstraint("ck_engineering_source_inheritance_kind", "kind IN ('Resume','Repair')");
                    table.ForeignKey(
                        name: "FK_engineering_source_inheritance_engineering_runs_parent_run_id",
                        column: x => x.parent_run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_engineering_source_inheritance_engineering_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "engineering_source_provenance",
                columns: table => new
                {
                    lease_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    work_item_id = table.Column<string>(type: "TEXT", maxLength: 48, nullable: false),
                    plan_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    before_source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    after_source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    changes_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engineering_source_provenance", x => x.lease_id);
                    table.ForeignKey(
                        name: "FK_engineering_source_provenance_engineering_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_engineering_source_provenance_inference_leases_lease_id",
                        column: x => x.lease_id,
                        principalTable: "inference_leases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "engineering_source_writes",
                columns: table => new
                {
                    sequence = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    run_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    before_source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    after_source_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    lease_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_engineering_source_writes", x => x.sequence);
                    table.ForeignKey(
                        name: "FK_engineering_source_writes_engineering_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "engineering_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_engineering_source_inheritance_parent_run_id",
                table: "engineering_source_inheritance",
                column: "parent_run_id");

            migrationBuilder.CreateIndex(
                name: "IX_engineering_source_provenance_run_id",
                table: "engineering_source_provenance",
                column: "run_id");

            migrationBuilder.CreateIndex(
                name: "IX_engineering_source_writes_lease_id",
                table: "engineering_source_writes",
                column: "lease_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_engineering_source_writes_run_id_sequence",
                table: "engineering_source_writes",
                columns: new[] { "run_id", "sequence" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "engineering_source_inheritance");

            migrationBuilder.DropTable(
                name: "engineering_source_provenance");

            migrationBuilder.DropTable(
                name: "engineering_source_writes");

            migrationBuilder.DropColumn(
                name: "model_digest",
                table: "inference_leases");

            migrationBuilder.DropColumn(
                name: "response_sha256",
                table: "inference_leases");
        }
    }
}
