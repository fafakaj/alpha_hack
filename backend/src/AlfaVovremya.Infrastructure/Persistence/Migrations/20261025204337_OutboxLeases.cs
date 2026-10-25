using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlfaVovremya.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OutboxLeases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "LockedBy",
                table: "outbox_messages",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LockedUntil",
                table: "outbox_messages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Step",
                table: "outbox_messages",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LockedBy",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "LockedUntil",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "Step",
                table: "outbox_messages");
        }
    }
}
