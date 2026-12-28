using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations;

public partial class ProjectFrameworkTarget : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "framework", table: "projects", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>(name: "framework_version", table: "projects", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<string>(name: "framework_target_digest", table: "projects", type: "TEXT",
            maxLength: 64, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "framework", table: "projects");
        migrationBuilder.DropColumn(name: "framework_version", table: "projects");
        migrationBuilder.DropColumn(name: "framework_target_digest", table: "projects");
    }
}
