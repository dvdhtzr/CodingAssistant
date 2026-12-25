using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AtlasImportOrigin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "artifact_sha256",
                table: "atlas_imports",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "origin",
                table: "atlas_imports",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_atlas_imports_project_id_artifact_sha256",
                table: "atlas_imports",
                columns: new[] { "project_id", "artifact_sha256" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_atlas_imports_project_id_artifact_sha256",
                table: "atlas_imports");

            migrationBuilder.DropColumn(
                name: "artifact_sha256",
                table: "atlas_imports");

            migrationBuilder.DropColumn(
                name: "origin",
                table: "atlas_imports");
        }
    }
}
