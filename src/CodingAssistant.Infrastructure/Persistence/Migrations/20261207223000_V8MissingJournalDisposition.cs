using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    public partial class V8MissingJournalDisposition : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "native_missing_journal_dispositions",
                columns: table => new
                {
                    attempt_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    binding_json = table.Column<string>(type: "TEXT", maxLength: 16384, nullable: false),
                    observation_json = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false),
                    observer_binding_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    plan_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    confirmation_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    receipt_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    recorded_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_native_missing_journal_dispositions", x => x.attempt_id);
                    table.ForeignKey(
                        name: "FK_native_missing_journal_dispositions_native_dispatch_obligations_attempt_id",
                        column: x => x.attempt_id,
                        principalTable: "native_dispatch_obligations",
                        principalColumn: "attempt_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_native_missing_journal_dispositions_receipt_sha256",
                table: "native_missing_journal_dispositions",
                column: "receipt_sha256",
                unique: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // A downgrade must never silently discard a durable recovery decision.
            migrationBuilder.Sql("CREATE TABLE ca_missing_journal_downgrade_guard (value INTEGER CHECK(value = 0));");
            migrationBuilder.Sql("INSERT INTO ca_missing_journal_downgrade_guard SELECT COUNT(*) FROM native_missing_journal_dispositions;");
            migrationBuilder.Sql("DROP TABLE ca_missing_journal_downgrade_guard;");
            migrationBuilder.DropTable(name: "native_missing_journal_dispositions");
        }
    }
}
