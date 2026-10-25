using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlfaVovremya.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OneOpenApplicationPerProduct : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Данные до индекса могли содержать дубли (две открытые заявки на продукт): оставляем последнюю,
            // остальные отменяем с записью в журнале — иначе индекс не создастся и API не стартует
            migrationBuilder.Sql("""
                CREATE TEMP TABLE duplicate_applications ON COMMIT DROP AS
                SELECT "Id", "Status" FROM (
                    SELECT "Id", "Status", row_number() OVER (PARTITION BY "CompanyInn", "Product" ORDER BY "CreatedAt" DESC) AS rn
                    FROM loan_applications
                    WHERE "Status" NOT IN ('Rejected', 'Cancelled', 'Disbursed')) ranked
                WHERE rn > 1;
                INSERT INTO application_history ("ApplicationId", "At", "From", "To", "Actor", "Note")
                SELECT "Id", now(), "Status", 'Cancelled', 'Миграция', 'Дубль открытой заявки на тот же продукт'
                FROM duplicate_applications;
                UPDATE loan_applications SET "Status" = 'Cancelled', "UpdatedAt" = now()
                WHERE "Id" IN (SELECT "Id" FROM duplicate_applications);
                """);

            migrationBuilder.CreateIndex(
                name: "ux_loan_applications_open_product",
                table: "loan_applications",
                columns: new[] { "CompanyInn", "Product" },
                unique: true,
                filter: "\"Status\" NOT IN ('Rejected', 'Cancelled', 'Disbursed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_loan_applications_open_product",
                table: "loan_applications");
        }
    }
}
