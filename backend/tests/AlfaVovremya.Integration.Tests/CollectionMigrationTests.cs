using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Persistence.Migrations;
using AlfaVovremya.Infrastructure.Documents;
using Amazon.S3;
using Amazon.S3.Model;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Integration.Tests;

public sealed class CollectionMigrationTests
{
    private sealed class SyntheticStateObject(byte[] initial) : AmazonS3Client("test", "test", new AmazonS3Config { ServiceURL = "http://localhost:1" })
    {
        public byte[] Bytes = initial;
        public int Writes;
        private string ETag => $"v{Writes}";
        public override Task<GetObjectMetadataResponse> GetObjectMetadataAsync(string bucketName, string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GetObjectMetadataResponse { ETag = ETag });

        public override Task<GetObjectResponse> GetObjectAsync(GetObjectRequest request, CancellationToken cancellationToken = default)
        {
            var response = new GetObjectResponse { ResponseStream = new MemoryStream(Bytes), ETag = ETag };
            response.Metadata.Add("sha256", Convert.ToHexStringLower(SHA256.HashData(Bytes)));
            return Task.FromResult(response);
        }

        public override async Task<PutObjectResponse> PutObjectAsync(PutObjectRequest request, CancellationToken cancellationToken = default)
        {
            Assert.Equal(ETag, request.IfMatch);
            using var bytes = new MemoryStream();
            await request.InputStream.CopyToAsync(bytes, cancellationToken);
            Bytes = bytes.ToArray();
            ++Writes;
            return new PutObjectResponse { ETag = ETag };
        }
    }

    [Fact]
    public async Task S3_migrator_publishes_one_conditional_upgrade_and_can_restart()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("collection-upgrade-");
        try
        {
            var path = Path.Combine(dir.FullName, "snapshot.sqlite");
            var cs = $"Data Source={path};Pooling=False";
            await using (var old = new SqliteConnection(cs))
            {
                await old.OpenAsync(ct);
                await using var command = old.CreateCommand();
                command.CommandText = "CREATE TABLE application_documents(Id TEXT); CREATE TABLE application_history(Id TEXT); CREATE TABLE loan_applications(Id TEXT); INSERT INTO loan_applications VALUES('manual')";
                await command.ExecuteNonQueryAsync(ct);
            }
            var options = Options.Create(new DocumentStoreOptions());
            using var obj = new SyntheticStateObject(await File.ReadAllBytesAsync(path, ct));
            using var cache = new S3StateCache(obj, options);
            for (var run = 0; run < 2; run++)
            {
                using var session = new S3StateSession(obj, options, cache);
                await session.InitializeAsync(Options.Create(new PipelineOptions()), ct);
            }
            Assert.Equal(1, obj.Writes);
            await File.WriteAllBytesAsync(path, obj.Bytes, ct);
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(cs).Options, Options.Create(new PipelineOptions()));
            Assert.Equal("manual", await db.Database.SqlQueryRaw<string>("SELECT Id AS Value FROM loan_applications").SingleAsync(ct));
            Assert.Empty(await db.Set<CollectionRevision>().ToListAsync(ct));
        }
        finally { dir.Delete(true); }
    }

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
