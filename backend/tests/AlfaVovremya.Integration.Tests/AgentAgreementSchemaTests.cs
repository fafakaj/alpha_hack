using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Integration.Tests;

/// <summary>Состояние, созданное до агентских договоров, получает ту же таблицу, что и новое (EnsureCreated).</summary>
public sealed class AgentAgreementSchemaTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Upgrade_ddl_matches_ensure_created_and_round_trips()
    {
        var created = await ColumnsAsync(async connection =>
        {
            await using var db = Context(connection);
            await db.Database.EnsureCreatedAsync(Ct);
        });
        var upgraded = await ColumnsAsync(async connection =>
        {
            var (_, ddl) = S3StateSession.TableAdditions.Single(t => t.Table == "agent_agreements");
            await using var command = connection.CreateCommand();
            command.CommandText = ddl;
            await command.ExecuteNonQueryAsync(Ct);
            await using var db = Context(connection);
            var agent = new AgentRef("agent-1", "Ирина Соколова", "Брокер «Опора»");
            db.AgentAgreements.Add(AgentAgreement.Sign(agent, "АД-2026/014", new DateOnly(2026, 9, 1), "ИП Соколова Ирина Андреевна",
                "772800000014", "326774600000014", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync(Ct);
            db.ChangeTracker.Clear();
            var read = await new EfAgentAgreementRepository(db).FindAsync("agent-1", Ct);
            Assert.Equal(0.005m, read!.Rate);
            Assert.Equal(150_000m, read.MaxAmount);
            Assert.Equal(new DateOnly(2026, 9, 1), read.SignedOn);
        });
        Assert.Equal(created, upgraded);
    }

    private static AppDbContext Context(SqliteConnection connection) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).AddInterceptors(SqliteInvariantDecimals.Instance).Options,
            Options.Create(new PipelineOptions()));

    private static async Task<string[]> ColumnsAsync(Func<SqliteConnection, Task> build)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(Ct);
        await build(connection);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT name || ':' || type || ':' || "notnull" || ':' || pk FROM pragma_table_info('agent_agreements')
            UNION ALL SELECT 'index:' || name || ':' || "unique" FROM pragma_index_list('agent_agreements') WHERE origin = 'c'
            ORDER BY 1
            """;
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) rows.Add(reader.GetString(0));
        return [.. rows];
    }
}
