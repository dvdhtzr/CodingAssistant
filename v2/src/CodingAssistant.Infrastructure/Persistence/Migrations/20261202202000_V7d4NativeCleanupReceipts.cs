using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    public partial class V7d4NativeCleanupReceipts : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "native_cleanup_receipts",
                columns: table => new
                {
                    attempt_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    container_id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    identity_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    journal_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    observation_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    observer_binding_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    receipt_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    recorded_utc = table.Column<string>(type: "TEXT", nullable: false),
                    request_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    response_json = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_native_cleanup_receipts", x => x.attempt_id);
                    table.ForeignKey(
                        name: "FK_native_cleanup_receipts_native_dispatch_obligations_attempt_id",
                        column: x => x.attempt_id,
                        principalTable: "native_dispatch_obligations",
                        principalColumn: "attempt_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_native_cleanup_receipts_receipt_sha256",
                table: "native_cleanup_receipts",
                column: "receipt_sha256",
                unique: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "native_cleanup_receipts");
        }
    }
}
