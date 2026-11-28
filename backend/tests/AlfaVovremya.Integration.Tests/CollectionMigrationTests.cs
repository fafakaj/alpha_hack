using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Persistence.Migrations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Integration.Tests;

public sealed class CollectionMigrationTests
{
    [Fact]
    public async Task Previous_object_state_gains_dossier_storage_once_and_keeps_manual_rows()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options, Options.Create(new PipelineOptions()));
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE loan_applications(Id TEXT PRIMARY KEY, Status TEXT); INSERT INTO loan_applications VALUES('manual', 'Draft')", ct);
        Assert.True(await CollectionDossiers.UpgradeSqliteAsync(connection, ct));
        Assert.False(await CollectionDossiers.UpgradeSqliteAsync(connection, ct));
        Assert.Empty(await db.Set<CollectionRevision>().ToArrayAsync(ct));
        Assert.Equal("Draft", await db.Database.SqlQueryRaw<string>("SELECT Status AS Value FROM loan_applications WHERE Id='manual'").SingleAsync(ct));
        var first = new CollectionRevision { DossierId = Guid.NewGuid(), Revision = 1, CompanyInn = "7704301663", MandateId = Guid.NewGuid(),
            AgentId = "agent-1", Status = "collecting", Actor = "client/7704301663", OperationKey = "start", Fingerprint = "hash", Snapshot = "{}" };
        db.Add(first);
        await db.SaveChangesAsync(ct);
        Assert.Equal(first.DossierId, (await db.Set<CollectionRevision>().AsNoTracking().SingleAsync(ct)).DossierId);
    }

    [Fact]
    public void Postgres_migration_matches_snapshot_and_only_adds_collection_tables()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=unused").Options, Options.Create(new PipelineOptions()));
        Assert.False(db.Database.HasPendingModelChanges());
        var sql = db.GetService<IMigrator>().GenerateScript("20261126004500_PreserveSnapshotArchiveKeys", "20261128000000_CollectionDossiers");
        Assert.Contains("CREATE TABLE collection_revisions", sql);
        Assert.Contains("CREATE UNIQUE INDEX", sql);
        Assert.DoesNotContain("loan_applications", sql);
    }
}
