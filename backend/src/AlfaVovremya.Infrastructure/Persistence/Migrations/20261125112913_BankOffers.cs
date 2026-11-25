using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlfaVovremya.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BankOffers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bank_offers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyInn = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Product = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    TermMonths = table.Column<int>(type: "integer", nullable: false),
                    Rate = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: false),
                    MonthlyPayment = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Collateral = table.Column<bool>(type: "boolean", nullable: false),
                    CollateralType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    CollateralValue = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    Trigger = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Reasons = table.Column<string>(type: "jsonb", nullable: false),
                    Priority = table.Column<decimal>(type: "numeric(5,1)", precision: 5, scale: 1, nullable: false),
                    NeedsAnalyst = table.Column<bool>(type: "boolean", nullable: false),
                    WithBureau = table.Column<bool>(type: "boolean", nullable: false),
                    Control = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ValidUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EventOn = table.Column<DateOnly>(type: "date", nullable: true),
                    Channel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    AgentId = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    SentBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ViewedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PostponedUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DismissReason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: true),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: true),
                    PolicyVersion = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ModelVersion = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Internal = table.Column<string>(type: "jsonb", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_bank_offers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "offer_campaigns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Product = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Trigger = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    MinPriority = table.Column<decimal>(type: "numeric(5,1)", precision: 5, scale: 1, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LaunchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    StoppedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Sent = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_offer_campaigns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "offer_preferences",
                columns: table => new
                {
                    CompanyInn = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    SoftBureau = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_offer_preferences", x => x.CompanyInn);
                });

            migrationBuilder.CreateIndex(
                name: "IX_bank_offers_AgentId",
                table: "bank_offers",
                column: "AgentId",
                filter: "\"AgentId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_bank_offers_ApplicationId",
                table: "bank_offers",
                column: "ApplicationId",
                filter: "\"ApplicationId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_bank_offers_Status_Priority",
                table: "bank_offers",
                columns: new[] { "Status", "Priority" });

            migrationBuilder.CreateIndex(
                name: "ux_bank_offers_open",
                table: "bank_offers",
                columns: new[] { "CompanyInn", "Product" },
                unique: true,
                filter: "\"Status\" IN ('New', 'Sent', 'Viewed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bank_offers");

            migrationBuilder.DropTable(
                name: "offer_campaigns");

            migrationBuilder.DropTable(
                name: "offer_preferences");
        }
    }
}
