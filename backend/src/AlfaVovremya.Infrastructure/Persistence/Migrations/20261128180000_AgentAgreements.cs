using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AlfaVovremya.Infrastructure.Persistence.Migrations;

/// <summary>Агентские договоры банка с агентами: сторона, налоговый режим, ставка, потолок и день выплаты.</summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261128180000_AgentAgreements")]
public sealed class AgentAgreements : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "agent_agreements",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                AgentId = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                Number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                SignedOn = table.Column<DateOnly>(type: "date", nullable: false),
                LegalName = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                Inn = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                Ogrnip = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: false),
                TaxRegime = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                Rate = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: false),
                MaxAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                PayoutDay = table.Column<int>(type: "integer", nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_agent_agreements", x => x.Id));

        migrationBuilder.CreateIndex(name: "IX_agent_agreements_AgentId", table: "agent_agreements", column: "AgentId", unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable(name: "agent_agreements");
}
