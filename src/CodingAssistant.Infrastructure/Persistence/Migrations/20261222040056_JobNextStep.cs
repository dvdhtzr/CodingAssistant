using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JobNextStep : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            // One ALTER with its constraint. EF's AddCheckConstraint would rebuild the whole jobs table.
            // Jobs that finished before this upgrade keep NULL: whether their next step ran was never recorded.
            migrationBuilder.Sql("""
                ALTER TABLE jobs ADD COLUMN next_step TEXT NULL
                    CONSTRAINT ck_jobs_next_step CHECK (next_step IS NULL OR next_step IN ('Pending','Done','Stopped'));
                """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql("ALTER TABLE jobs DROP COLUMN next_step;");
    }
}
