using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlfaVovremya.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DocumentObjects : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "document_objects",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    ContentType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    StoredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_objects", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_document_objects_ApplicationId",
                table: "document_objects",
                column: "ApplicationId");

            migrationBuilder.CreateIndex(
                name: "IX_document_objects_Key",
                table: "document_objects",
                column: "Key",
                unique: true,
                filter: "\"Key\" IS NOT NULL");
        
            // Прежние файлы получают запись: ключ пуст — содержимое ещё в БД
            migrationBuilder.Sql("""
                INSERT INTO document_objects ("Id", "ApplicationId", "Key", "Sha256", "SizeBytes", "ContentType", "StoredAt")
                SELECT c."Id", c."ApplicationId", NULL, c."Sha256", length(c."Content"), coalesce(d."ContentType", 'application/octet-stream'), c."StoredAt"
                FROM document_contents c LEFT JOIN application_documents d ON d."Id" = c."Id"
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "document_objects");
        }
    }
}
