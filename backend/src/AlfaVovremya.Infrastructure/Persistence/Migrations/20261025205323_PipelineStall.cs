using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlfaVovremya.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PipelineStall : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StallReason",
                table: "loan_applications",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StalledAt",
                table: "loan_applications",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_loan_applications_StalledAt",
                table: "loan_applications",
                column: "StalledAt",
                filter: "\"StalledAt\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_loan_applications_StalledAt",
                table: "loan_applications");

            migrationBuilder.DropColumn(
                name: "StallReason",
                table: "loan_applications");

            migrationBuilder.DropColumn(
                name: "StalledAt",
                table: "loan_applications");
        }
    }
}
