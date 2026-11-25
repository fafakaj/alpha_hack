using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlfaVovremya.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AgentCabinet : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "BankOfferId",
                table: "loan_applications",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "StartedAt",
                table: "draft_checks",
                type: "timestamp with time zone",
                nullable: true,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone");

            migrationBuilder.AlterColumn<string>(
                name: "Message",
                table: "draft_checks",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(300)",
                oldMaxLength: 300);

            migrationBuilder.AlterColumn<string>(
                name: "Gate",
                table: "draft_checks",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldMaxLength: 20);

            migrationBuilder.AlterColumn<string>(
                name: "Action",
                table: "draft_checks",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(100)",
                oldMaxLength: 100,
                oldNullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "draft_checks",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ConfirmedAt",
                table: "ai_actions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UndoneAt",
                table: "ai_actions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE draft_checks SET "Gate" = upper(regexp_replace("Gate", '([a-z0-9])([A-Z])', '\1_\2', 'g'))
                  WHERE "Gate" <> upper("Gate");

                INSERT INTO draft_checks ("Id","ApplicationId","Revision","Gate","Status","Message","Attempt")
                SELECT gen_random_uuid(), a."Id", a."DraftRevision", gate, 'Queued', 'Ожидает проверки', 0
                FROM loan_applications a CROSS JOIN unnest(ARRAY['CLIENT_ACTIVE','MANDATE_VALID','TERMS_ALLOWED',
                    'NO_DUPLICATE','DOCS_READY','TURNOVER_KNOWN','DATA_FRESH','OFFER_MATCH']) AS gate
                WHERE a."Channel" = 'Agent' AND a."Status" = 'Draft'
                ON CONFLICT ("ApplicationId","Revision","Gate") DO NOTHING;

                UPDATE draft_checks c SET "Status" = 'Queued', "StartedAt" = NULL, "FinishedAt" = NULL,
                    "Action" = NULL, "Message" = 'Ожидает проверки'
                FROM loan_applications a WHERE c."ApplicationId" = a."Id" AND a."Status" = 'Draft'
                    AND c."Revision" = a."DraftRevision" AND EXISTS (
                        SELECT 1 FROM outbox_messages m WHERE m."Kind" = 'DraftCheck' AND m."SubjectId" = a."Id"
                        AND m."Step" = c."Revision"::text AND m."ProcessedAt" IS NULL);

                INSERT INTO outbox_messages ("Kind","SubjectId","CreatedAt","AvailableAt","Attempts")
                SELECT 'DraftCheck', c."Id", now(), now(), 0
                FROM draft_checks c JOIN loan_applications a ON a."Id" = c."ApplicationId" AND a."DraftRevision" = c."Revision"
                WHERE a."Status" = 'Draft' AND c."Status" IN ('Queued','Running') AND NOT EXISTS (
                    SELECT 1 FROM outbox_messages m WHERE m."Kind" = 'DraftCheck' AND m."SubjectId" = c."Id"
                    AND m."Step" IS NULL AND m."ProcessedAt" IS NULL);
                UPDATE outbox_messages SET "ProcessedAt" = now(), "LockedUntil" = NULL
                WHERE "Kind" = 'DraftCheck' AND "Step" ~ '^[0-9]+$' AND "ProcessedAt" IS NULL;

                UPDATE ai_actions SET "ConfirmedAt" = "DecidedAt" WHERE "Status" = 'Confirmed';
                UPDATE ai_actions SET "UndoneAt" = "DecidedAt" WHERE "Status" = 'RolledBack';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO outbox_messages ("Kind","SubjectId","Step","CreatedAt","AvailableAt","Attempts")
                SELECT DISTINCT 'DraftCheck', c."ApplicationId", c."Revision"::text, now(), now(), 0 FROM draft_checks c
                JOIN loan_applications a ON a."Id" = c."ApplicationId" AND a."DraftRevision" = c."Revision"
                WHERE a."Status"='Draft' AND c."Status" IN ('Queued','Running','Failed');
                UPDATE outbox_messages SET "ProcessedAt"=now(), "LockedUntil"=NULL WHERE "Kind"='DraftCheck'
                    AND "Step" IS NULL AND "ProcessedAt" IS NULL;
                UPDATE draft_checks SET "Gate" = replace(initcap(lower("Gate")), '_', ''), "StartedAt"=coalesce("StartedAt","FinishedAt",now()),
                    "Status" = CASE WHEN "Status"='Superseded' THEN 'Queued' ELSE "Status" END;
                """);

            migrationBuilder.DropColumn(
                name: "BankOfferId",
                table: "loan_applications");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "draft_checks");

            migrationBuilder.DropColumn(
                name: "ConfirmedAt",
                table: "ai_actions");

            migrationBuilder.DropColumn(
                name: "UndoneAt",
                table: "ai_actions");

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "StartedAt",
                table: "draft_checks",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)),
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Message",
                table: "draft_checks",
                type: "character varying(300)",
                maxLength: 300,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AlterColumn<string>(
                name: "Gate",
                table: "draft_checks",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(24)",
                oldMaxLength: 24);

            migrationBuilder.AlterColumn<string>(
                name: "Action",
                table: "draft_checks",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);
        }
    }
}
