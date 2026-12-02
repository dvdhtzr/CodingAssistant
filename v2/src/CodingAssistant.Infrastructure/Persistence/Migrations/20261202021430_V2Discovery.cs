using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodingAssistant.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class V2Discovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "interview_messages",
                columns: table => new
                {
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    sequence = table.Column<int>(type: "INTEGER", nullable: false),
                    speaker = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    content = table.Column<string>(type: "TEXT", maxLength: 3000, nullable: false),
                    choice_kind = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    choice_options_json = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_interview_messages", x => new { x.project_id, x.sequence });
                    table.CheckConstraint("ck_interview_messages_choice_kind", "choice_kind IS NULL OR choice_kind IN ('Single','Multiple')");
                    table.CheckConstraint("ck_interview_messages_sequence", "sequence > 0");
                    table.CheckConstraint("ck_interview_messages_speaker", "speaker IN ('Owner','Assistant')");
                    table.ForeignKey(
                        name: "FK_interview_messages_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "interview_sessions",
                columns: table => new
                {
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    ready_for_specification = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_interview_sessions", x => x.project_id);
                    table.ForeignKey(
                        name: "FK_interview_sessions_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "skill_reviews",
                columns: table => new
                {
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    skill_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    revision = table.Column<int>(type: "INTEGER", nullable: false),
                    role = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    version = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    content_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    license = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    review_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    decision = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    local_use_confirmed = table.Column<bool>(type: "INTEGER", nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_skill_reviews", x => new { x.project_id, x.skill_name, x.revision });
                    table.CheckConstraint("ck_skill_reviews_decision", "decision IN ('ApproveLocalUse','Revoke')");
                    table.CheckConstraint("ck_skill_reviews_revision", "revision BETWEEN 1 AND 100");
                    table.CheckConstraint("ck_skill_reviews_role", "role IN ('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')");
                    table.ForeignKey(
                        name: "FK_skill_reviews_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "skill_uses",
                columns: table => new
                {
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    request_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    skill_name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    role = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    review_revision = table.Column<int>(type: "INTEGER", nullable: false),
                    review_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    content_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    operation = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    context_sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    finished_utc = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_skill_uses", x => new { x.project_id, x.request_id });
                    table.CheckConstraint("ck_skill_uses_role", "role IN ('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')");
                    table.CheckConstraint("ck_skill_uses_status", "status IN ('Admitted','ResponseReturned','CallFailed')");
                    table.ForeignKey(
                        name: "FK_skill_uses_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "specifications",
                columns: table => new
                {
                    project_id = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    version = table.Column<int>(type: "INTEGER", nullable: false),
                    model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    content = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: false),
                    sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    created_utc = table.Column<string>(type: "TEXT", nullable: false),
                    approved_utc = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_specifications", x => new { x.project_id, x.version });
                    table.CheckConstraint("ck_specifications_status", "status IN ('Draft','Approved','Superseded')");
                    table.CheckConstraint("ck_specifications_version", "version > 0");
                    table.ForeignKey(
                        name: "FK_specifications_projects_project_id",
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
                name: "interview_messages");

            migrationBuilder.DropTable(
                name: "interview_sessions");

            migrationBuilder.DropTable(
                name: "skill_reviews");

            migrationBuilder.DropTable(
                name: "skill_uses");

            migrationBuilder.DropTable(
                name: "specifications");
        }
    }
}
