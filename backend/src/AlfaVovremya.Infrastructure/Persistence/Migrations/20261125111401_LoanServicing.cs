using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlfaVovremya.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LoanServicing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_agent_commissions_ApplicationId",
                table: "agent_commissions");

            migrationBuilder.AddColumn<Guid>(
                name: "LoanId",
                table: "notifications",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "AccrualFrom",
                table: "loans",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "AccruedCarry",
                table: "loans",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "Discrepancy",
                table: "loans",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "DrawnSince",
                table: "loans",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "AccruedFee",
                table: "loan_schedule_items",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "AccruedInterest",
                table: "loan_schedule_items",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "Note",
                table: "loan_operations",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReversalOf",
                table: "loan_operations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TrancheAdvice",
                table: "loan_applications",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Tranches",
                table: "loan_applications",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TrancheNo",
                table: "agent_commissions",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateTable(
                name: "loan_bucket_moves",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    On = table.Column<DateOnly>(type: "date", nullable: false),
                    From = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    To = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    LoanId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_loan_bucket_moves", x => x.Id);
                    table.ForeignKey(
                        name: "FK_loan_bucket_moves_loans_LoanId",
                        column: x => x.LoanId,
                        principalTable: "loans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "loan_signals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Level = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Message = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Advice = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    RaisedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    RaisedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LoanId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_loan_signals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_loan_signals_loans_LoanId",
                        column: x => x.LoanId,
                        principalTable: "loans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "restructurings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    GraceMonths = table.Column<int>(type: "integer", nullable: false),
                    ExtendMonths = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RequestedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    RequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FirstSignedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FirstSignedLogin = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    DecidedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Dscr = table.Column<double>(type: "double precision", nullable: true),
                    AppliedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    LoanId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_restructurings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_restructurings_loans_LoanId",
                        column: x => x.LoanId,
                        principalTable: "loans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tranche_documents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TrancheNo = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FileName = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    UploadedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LoanId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tranche_documents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_tranche_documents_loans_LoanId",
                        column: x => x.LoanId,
                        principalTable: "loans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tranches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    No = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    PlannedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Purpose = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Document = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FirstSignedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FirstSignedLogin = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    DecidedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    DisbursedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    Comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    LoanId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tranches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_tranches_loans_LoanId",
                        column: x => x.LoanId,
                        principalTable: "loans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_loans_Discrepancy",
                table: "loans",
                column: "Discrepancy",
                filter: "\"Discrepancy\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_loan_operations_ReversalOf",
                table: "loan_operations",
                column: "ReversalOf",
                unique: true,
                filter: "\"ReversalOf\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_agent_commissions_ApplicationId_TrancheNo",
                table: "agent_commissions",
                columns: new[] { "ApplicationId", "TrancheNo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_loan_bucket_moves_LoanId",
                table: "loan_bucket_moves",
                column: "LoanId");

            migrationBuilder.CreateIndex(
                name: "IX_loan_signals_LoanId_Code",
                table: "loan_signals",
                columns: new[] { "LoanId", "Code" },
                unique: true,
                filter: "\"ResolvedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_restructurings_open",
                table: "restructurings",
                column: "LoanId",
                unique: true,
                filter: "\"Status\" IN ('Requested', 'AwaitingSecond')");

            migrationBuilder.CreateIndex(
                name: "IX_tranche_documents_LoanId",
                table: "tranche_documents",
                column: "LoanId");

            migrationBuilder.CreateIndex(
                name: "IX_tranches_LoanId_No",
                table: "tranches",
                columns: new[] { "LoanId", "No" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_tranches_requested",
                table: "tranches",
                column: "LoanId",
                unique: true,
                filter: "\"Status\" = 'Requested'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "loan_bucket_moves");

            migrationBuilder.DropTable(
                name: "loan_signals");

            migrationBuilder.DropTable(
                name: "restructurings");

            migrationBuilder.DropTable(
                name: "tranche_documents");

            migrationBuilder.DropTable(
                name: "tranches");

            migrationBuilder.DropIndex(
                name: "IX_loans_Discrepancy",
                table: "loans");

            migrationBuilder.DropIndex(
                name: "IX_loan_operations_ReversalOf",
                table: "loan_operations");

            migrationBuilder.DropIndex(
                name: "IX_agent_commissions_ApplicationId_TrancheNo",
                table: "agent_commissions");

            migrationBuilder.DropColumn(
                name: "LoanId",
                table: "notifications");

            migrationBuilder.DropColumn(
                name: "AccrualFrom",
                table: "loans");

            migrationBuilder.DropColumn(
                name: "AccruedCarry",
                table: "loans");

            migrationBuilder.DropColumn(
                name: "Discrepancy",
                table: "loans");

            migrationBuilder.DropColumn(
                name: "DrawnSince",
                table: "loans");

            migrationBuilder.DropColumn(
                name: "AccruedFee",
                table: "loan_schedule_items");

            migrationBuilder.DropColumn(
                name: "AccruedInterest",
                table: "loan_schedule_items");

            migrationBuilder.DropColumn(
                name: "Note",
                table: "loan_operations");

            migrationBuilder.DropColumn(
                name: "ReversalOf",
                table: "loan_operations");

            migrationBuilder.DropColumn(
                name: "TrancheAdvice",
                table: "loan_applications");

            migrationBuilder.DropColumn(
                name: "Tranches",
                table: "loan_applications");

            migrationBuilder.DropColumn(
                name: "TrancheNo",
                table: "agent_commissions");

            migrationBuilder.CreateIndex(
                name: "IX_agent_commissions_ApplicationId",
                table: "agent_commissions",
                column: "ApplicationId",
                unique: true);
        }
    }
}
