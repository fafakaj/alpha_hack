using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlfaVovremya.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AgentChannel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_loan_applications_open_product",
                table: "loan_applications");

            migrationBuilder.AddColumn<string>(
                name: "AgentId",
                table: "loan_applications",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AgentName",
                table: "loan_applications",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AgentOrganization",
                table: "loan_applications",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Channel",
                table: "loan_applications",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Direct");

            migrationBuilder.AddColumn<int>(
                name: "DraftRevision",
                table: "loan_applications",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SubmittedAt",
                table: "loan_applications",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ActorId",
                table: "application_history",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Role",
                table: "application_history",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            // Данные до агентского канала: все заявки подал сам клиент, в момент создания. Роль автора в журнале — по его имени
            migrationBuilder.Sql("""
                UPDATE loan_applications SET "SubmittedAt" = "CreatedAt";
                UPDATE application_history SET "Role" = CASE
                    WHEN "Actor" LIKE 'Клиент%' THEN 'Client'
                    WHEN "Actor" LIKE 'Андеррайтер%' THEN 'Underwriter'
                    ELSE 'System' END;
                """);

            migrationBuilder.CreateTable(
                name: "agent_commissions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentId = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    BaseAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Rate = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    AccruedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_commissions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_agent_commissions_loan_applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "loan_applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "agent_mandates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AgentId = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    AgentName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    AgentOrganization = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CompanyInn = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Rights = table.Column<int>(type: "integer", nullable: false),
                    TermDays = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ConfirmedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ValidUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DecidedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_mandates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "notifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RecipientId = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Title = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: true),
                    MandateId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notifications", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_loan_applications_AgentId",
                table: "loan_applications",
                column: "AgentId",
                filter: "\"AgentId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_loan_applications_open_product",
                table: "loan_applications",
                columns: new[] { "CompanyInn", "Product" },
                unique: true,
                filter: "\"Status\" NOT IN ('Rejected', 'Cancelled', 'Disbursed', 'Draft', 'AwaitingClient')");

            migrationBuilder.CreateIndex(
                name: "IX_agent_commissions_AgentId",
                table: "agent_commissions",
                column: "AgentId");

            migrationBuilder.CreateIndex(
                name: "IX_agent_commissions_ApplicationId",
                table: "agent_commissions",
                column: "ApplicationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_agent_mandates_CompanyInn",
                table: "agent_mandates",
                column: "CompanyInn");

            migrationBuilder.CreateIndex(
                name: "ux_agent_mandates_open",
                table: "agent_mandates",
                columns: new[] { "AgentId", "CompanyInn" },
                unique: true,
                filter: "\"Status\" IN ('Pending', 'Active')");

            migrationBuilder.CreateIndex(
                name: "IX_notifications_Role_RecipientId_CreatedAt",
                table: "notifications",
                columns: new[] { "Role", "RecipientId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Прежняя версия не знает черновиков агента: закрываем их, иначе прежний индекс открытых заявок может не создаться
            migrationBuilder.Sql("""
                UPDATE loan_applications SET "Status" = 'Cancelled' WHERE "Status" IN ('Draft', 'AwaitingClient');
                UPDATE application_history SET "From" = NULL WHERE "From" IN ('Draft', 'AwaitingClient');
                UPDATE application_history SET "To" = 'Cancelled' WHERE "To" IN ('Draft', 'AwaitingClient');
                """);

            migrationBuilder.DropTable(
                name: "agent_commissions");

            migrationBuilder.DropTable(
                name: "agent_mandates");

            migrationBuilder.DropTable(
                name: "notifications");

            migrationBuilder.DropIndex(
                name: "IX_loan_applications_AgentId",
                table: "loan_applications");

            migrationBuilder.DropIndex(
                name: "ux_loan_applications_open_product",
                table: "loan_applications");

            migrationBuilder.DropColumn(
                name: "AgentId",
                table: "loan_applications");

            migrationBuilder.DropColumn(
                name: "AgentName",
                table: "loan_applications");

            migrationBuilder.DropColumn(
                name: "AgentOrganization",
                table: "loan_applications");

            migrationBuilder.DropColumn(
                name: "Channel",
                table: "loan_applications");

            migrationBuilder.DropColumn(
                name: "DraftRevision",
                table: "loan_applications");

            migrationBuilder.DropColumn(
                name: "SubmittedAt",
                table: "loan_applications");

            migrationBuilder.DropColumn(
                name: "ActorId",
                table: "application_history");

            migrationBuilder.DropColumn(
                name: "Role",
                table: "application_history");

            migrationBuilder.CreateIndex(
                name: "ux_loan_applications_open_product",
                table: "loan_applications",
                columns: new[] { "CompanyInn", "Product" },
                unique: true,
                filter: "\"Status\" NOT IN ('Rejected', 'Cancelled', 'Disbursed')");
        }
    }
}
