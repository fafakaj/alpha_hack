using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Integration.Tests;

/// <summary>Состояние в S3, созданное до ИИ-ассистента, получает ту же таблицу возвратов и колонку заявки, что и новое (EnsureCreated).</summary>
public sealed class ClientCashbackSchemaTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Upgrade_ddl_matches_ensure_created()
    {
        var created = await SchemaAsync(async connection =>
        {
            await using var db = Context(connection);
            await db.Database.EnsureCreatedAsync(Ct);
        });
        var upgraded = await SchemaAsync(async connection =>
        {
            // Заявки — как в старом состоянии: без колонки возврата; таблица возвратов — из DDL апгрейда
            await using (var db = Context(connection)) await db.Database.EnsureCreatedAsync(Ct);
            await ExecAsync(connection, "DROP TABLE client_cashbacks; ALTER TABLE loan_applications DROP COLUMN CashbackRate;");
            await ExecAsync(connection, "ALTER TABLE loan_applications ADD COLUMN CashbackRate TEXT;");
            await ExecAsync(connection, S3StateSession.TableAdditions.Single(t => t.Table == "client_cashbacks").Ddl);
        });
        Assert.Equal(created, upgraded);
    }

    private static async Task ExecAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static AppDbContext Context(SqliteConnection connection) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).AddInterceptors(SqliteInvariantDecimals.Instance).Options,
            Options.Create(new PipelineOptions()));

    private static async Task<string[]> SchemaAsync(Func<SqliteConnection, Task> build)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(Ct);
        await build(connection);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT name || ':' || type || ':' || "notnull" || ':' || pk || ':' || coalesce(dflt_value, '') FROM pragma_table_info('client_cashbacks')
            UNION ALL SELECT 'index:' || name || ':' || "unique" FROM pragma_index_list('client_cashbacks') WHERE origin = 'c'
            UNION ALL SELECT 'fk:' || "table" || ':' || "from" || ':' || on_delete FROM pragma_foreign_key_list('client_cashbacks')
            UNION ALL SELECT 'app:' || name || ':' || type || ':' || "notnull" FROM pragma_table_info('loan_applications') WHERE name = 'CashbackRate'
            ORDER BY 1
            """;
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) rows.Add(reader.GetString(0));
        return [.. rows];
    }
}
