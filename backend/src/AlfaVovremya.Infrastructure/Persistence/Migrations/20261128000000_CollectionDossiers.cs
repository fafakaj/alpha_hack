using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AlfaVovremya.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261128000000_CollectionDossiers")]
public sealed class CollectionDossiers : Migration
{
    // SQLite stores GUIDs as text and UTC timestamps as ticks (ObjectStateSchema).
    private const string Indexes = """
        CREATE UNIQUE INDEX "IX_collection_revisions_Actor_OperationKey" ON collection_revisions ("Actor","OperationKey");
        CREATE INDEX "IX_collection_revisions_CompanyInn_DossierId" ON collection_revisions ("CompanyInn","DossierId");
        CREATE INDEX "IX_collection_revisions_AgentId_Status" ON collection_revisions ("AgentId","Status");
        CREATE INDEX "IX_collection_revisions_ReminderAt" ON collection_revisions ("ReminderAt");
        """;

    private static string Schema(string guid, string timestamp) => $"""
        CREATE TABLE collection_revisions (
            "DossierId" {guid} NOT NULL, "Revision" integer NOT NULL,
            "CompanyInn" text NOT NULL, "MandateId" {guid} NOT NULL, "AgentId" text NOT NULL,
            "Status" text NOT NULL, "Actor" text NOT NULL, "OperationKey" text NOT NULL,
            "Fingerprint" text NOT NULL, "Snapshot" text NOT NULL, "At" {timestamp} NOT NULL,
            "ReminderAt" {timestamp} NULL,
            CONSTRAINT "PK_collection_revisions" PRIMARY KEY ("DossierId","Revision"));
        {Indexes}
        """;

    internal static async Task<bool> UpgradeSqliteAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='collection_revisions'";
        if (await command.ExecuteScalarAsync(ct) is not null) return false;
        command.CommandText = Schema("TEXT", "INTEGER");
        await command.ExecuteNonQueryAsync(ct);
        return true;
    }
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(Schema("uuid", "timestamp with time zone"));
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("collection_revisions");
}
