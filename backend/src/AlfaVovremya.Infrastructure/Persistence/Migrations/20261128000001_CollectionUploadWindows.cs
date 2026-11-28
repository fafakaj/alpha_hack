using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AlfaVovremya.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261128000001_CollectionUploadWindows")]
public sealed class CollectionUploadWindows : Migration
{
    private const string Schema = """
        CREATE TABLE collection_upload_windows (
            "CompanyInn" text PRIMARY KEY, "Revision" integer NOT NULL,
            "Attempts" text NOT NULL, "Active" text NOT NULL);
        """;

    internal static async Task<bool> UpgradeSqliteAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='collection_upload_windows'";
        if (await cmd.ExecuteScalarAsync(ct) != null) return false;
        cmd.CommandText = Schema;
        await cmd.ExecuteNonQueryAsync(ct);
        return true;
    }

    protected override void Up(MigrationBuilder builder) => builder.Sql(Schema);
    protected override void Down(MigrationBuilder builder) => builder.DropTable("collection_upload_windows");
}
