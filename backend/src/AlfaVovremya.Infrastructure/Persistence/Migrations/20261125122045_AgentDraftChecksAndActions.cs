using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlfaVovremya.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AgentDraftChecksAndActions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_actions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentId = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CompanyInn = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Tool = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Request = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ModelVersion = table.Column<string>(type: "text", nullable: false),
                    Explanation = table.Column<string>(type: "text", nullable: false),
                    Product = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    TermMonths = table.Column<int>(type: "integer", nullable: false),
                    Purpose = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ProposedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Revision = table.Column<int>(type: "integer", nullable: true),
                    ConfirmedBy = table.Column<string>(type: "text", nullable: true),
                    ConfirmedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UndoneAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Result = table.Column<string>(type: "text", nullable: true),
                    Level = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_actions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "draft_checks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Gate = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Message = table.Column<string>(type: "text", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_draft_checks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_draft_checks_loan_applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "loan_applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql("""
                INSERT INTO draft_checks ("Id", "ApplicationId", "Revision", "Gate", "Status", "Message", "Attempt")
                SELECT gen_random_uuid(), a."Id", a."DraftRevision", g, 'Queued', 'Ожидает проверки', 0
                FROM loan_applications a CROSS JOIN unnest(ARRAY['CLIENT_ACTIVE', 'MANDATE_VALID', 'TERMS_ALLOWED',
                    'NO_DUPLICATE', 'DOCS_READY', 'TURNOVER_KNOWN', 'DATA_FRESH', 'OFFER_MATCH']) AS g
                WHERE a."Status" = 'Draft' AND a."Channel" = 'Agent';
                INSERT INTO outbox_messages ("Kind", "SubjectId", "CreatedAt", "AvailableAt", "Attempts")
                SELECT 'DraftCheck', "Id", now(), now(), 0 FROM draft_checks;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_ai_actions_AgentId_CompanyInn_ProposedAt",
                table: "ai_actions",
                columns: new[] { "AgentId", "CompanyInn", "ProposedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_actions_AgentId_ConfirmedAt",
                table: "ai_actions",
                columns: new[] { "AgentId", "ConfirmedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_draft_checks_ApplicationId_Revision_Gate",
                table: "draft_checks",
                columns: new[] { "ApplicationId", "Revision", "Gate" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_actions");

            migrationBuilder.DropTable(
                name: "draft_checks");
        }
    }
}
