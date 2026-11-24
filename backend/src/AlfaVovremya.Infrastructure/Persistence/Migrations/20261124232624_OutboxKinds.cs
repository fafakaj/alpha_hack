using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlfaVovremya.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OutboxKinds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_ProcessedAt_AvailableAt",
                table: "outbox_messages");

            // В Type было одно значение — PipelineStep; его заменяет Kind со значением по умолчанию Pipeline
            migrationBuilder.DropColumn(
                name: "Type",
                table: "outbox_messages");

            migrationBuilder.RenameColumn(
                name: "ApplicationId",
                table: "outbox_messages",
                newName: "SubjectId");

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "outbox_messages",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Pipeline");

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_Kind_ProcessedAt_AvailableAt",
                table: "outbox_messages",
                columns: new[] { "Kind", "ProcessedAt", "AvailableAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_Kind_ProcessedAt_AvailableAt",
                table: "outbox_messages");

            // Прежний код других видов не знает и принял бы их за шаги заявок
            migrationBuilder.Sql("""DELETE FROM outbox_messages WHERE "Kind" <> 'Pipeline'""");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "outbox_messages");

            migrationBuilder.RenameColumn(
                name: "SubjectId",
                table: "outbox_messages",
                newName: "ApplicationId");

            migrationBuilder.AddColumn<string>(
                name: "Type",
                table: "outbox_messages",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "PipelineStep");

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_ProcessedAt_AvailableAt",
                table: "outbox_messages",
                columns: new[] { "ProcessedAt", "AvailableAt" });
        }
    }
}
