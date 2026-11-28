using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlfaVovremya.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AiAgentCashback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "CashbackRate",
                table: "loan_applications",
                type: "numeric(9,6)",
                precision: 9,
                scale: 6,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "client_cashbacks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyInn = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    TrancheNo = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    BaseAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Rate = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    AccruedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_client_cashbacks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_client_cashbacks_loan_applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "loan_applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_client_cashbacks_ApplicationId_TrancheNo",
                table: "client_cashbacks",
                columns: new[] { "ApplicationId", "TrancheNo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_client_cashbacks_CompanyInn",
                table: "client_cashbacks",
                column: "CompanyInn");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "client_cashbacks");

            migrationBuilder.DropColumn(
                name: "CashbackRate",
                table: "loan_applications");
        }
    }
}
