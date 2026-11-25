using System.Text;
using AlfaVovremya.Application;
using AlfaVovremya.Infrastructure.Documents;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using AlfaVovremya.TestKit;
using Amazon.S3;
using Amazon.S3.Model;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>J10: файлы в S3-совместимом хранилище (SeaweedFS — тот же образ, что в docker-compose.yml).</summary>
[Collection(PostgresCollection.Name)]
public sealed class J10DocumentStoreTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Config = """{"identities":[{"name":"admin","credentials":[{"accessKey":"admin","secretKey":"admin-secret"}],"actions":["Admin","Read","Write","List"]}]}""";

    private readonly IContainer _storage = new ContainerBuilder("chrislusf/seaweedfs:3.97")
        .WithCommand("server", "-dir=/data", "-s3", "-s3.config=/etc/s3.json")
        .WithResourceMapping(Encoding.UTF8.GetBytes(Config), "/etc/s3.json")
        .WithPortBinding(8333, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Start Seaweed S3 API Server"))
        .Build();

    private readonly FixedTimeProvider _clock = new(DateTimeOffset.UtcNow);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dictionary<string, string?> Settings => new()
    {
        ["Documents:Store"] = "s3",
        ["Documents:ServiceUrl"] = $"http://{_storage.Hostname}:{_storage.GetMappedPublicPort(8333)}",
        ["Documents:AccessKey"] = "admin",
        ["Documents:SecretKey"] = "admin-secret",
    };

    public async ValueTask InitializeAsync()
    {
        await postgres.ResetAsync();
        await _storage.StartAsync(Ct);
        await using var services = Services();
        var s3 = services.GetRequiredService<IAmazonS3>();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await s3.PutBucketAsync("documents", Ct);
                return;
            }
            catch (Exception) when (attempt < 20)
            {
                await Task.Delay(500, Ct);
            }
        }
    }

    public async ValueTask DisposeAsync() => await _storage.DisposeAsync();

    private ServiceProvider Services(bool s3 = true) => postgres.CreateServices(_clock, settings: s3 ? Settings : null);

    private static Stream Bytes(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));

    private static async Task<Guid> AddAsync(IServiceProvider services, string text, bool save = true)
    {
        await using var scope = services.CreateAsyncScope();
        var id = Guid.NewGuid();
        await scope.ServiceProvider.GetRequiredService<IDocumentStore>().AddAsync(Guid.NewGuid(), id, Bytes(text), "application/pdf", Ct);
        if (save) await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync(Ct);
        return id;
    }

    private static async Task<string?> ReadAsync(IServiceProvider services, Guid id)
    {
        await using var scope = services.CreateAsyncScope();
        await using var stream = await scope.ServiceProvider.GetRequiredService<IDocumentStore>().OpenAsync(id, Ct);
        return stream is null ? null : await new StreamReader(stream).ReadToEndAsync(Ct);
    }

    [Fact]
    public async Task J10_R2_R3_file_goes_to_the_bucket_and_the_database_keeps_only_the_key()
    {
        await using var services = Services();
        var id = await AddAsync(services, "%PDF договор");
        Assert.Equal("%PDF договор", await ReadAsync(services, id));
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.DocumentObjects.SingleAsync(Ct);
        Assert.Matches("^documents/[0-9a-f]{32}/[0-9a-f]{32}$", row.Key); // ни имени файла, ни ИНН
        Assert.Equal(0, await db.DocumentContents.CountAsync(Ct));
        Assert.Null(await ReadAsync(services, Guid.NewGuid()));
        // Анонимно бакет закрыт
        using var http = new HttpClient();
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await http.GetAsync($"{Settings["Documents:ServiceUrl"]}/documents/{row.Key}", Ct)).StatusCode);
    }

    [Fact]
    public async Task J10_R4_stopped_storage_is_503_for_the_upload_and_nothing_is_written()
    {
        await using var services = Services();
        await _storage.StopAsync(Ct);
        await Assert.ThrowsAsync<ExternalSourceUnavailableException>(() => AddAsync(services, "файл"));
        await using var scope = services.CreateAsyncScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<AppDbContext>().DocumentObjects.CountAsync(Ct));
        var health = await ActivatorUtilities.CreateInstance<DocumentStoreHealthCheck>(services).CheckHealthAsync(new() { Registration = new("documents", _ => null!, Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded, null) }, Ct);
        Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded, health.Status);
    }

    [Fact]
    public async Task J10_R4_orphan_is_swept_after_a_day_and_a_recorded_file_stays()
    {
        await using var services = Services();
        var kept = await AddAsync(services, "нужный");
        await AddAsync(services, "сирота", save: false);
        async Task<int> SweepAsync()
        {
            await using var scope = services.CreateAsyncScope();
            return await ActivatorUtilities.CreateInstance<DocumentSweepHandler>(scope.ServiceProvider).SweepAsync(Ct);
        }
        Assert.Equal(0, await SweepAsync()); // моложе суток — вдруг запись ещё идёт
        _clock.Now = _clock.Now.AddHours(25);
        Assert.Equal(1, await SweepAsync());
        Assert.Equal("нужный", await ReadAsync(services, kept));
    }

    [Fact]
    public async Task J10_R5_damaged_object_is_not_given_out()
    {
        await using var services = Services();
        var id = await AddAsync(services, "оригинал");
        await using var scope = services.CreateAsyncScope();
        var key = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().DocumentObjects.SingleAsync(Ct)).Key;
        await services.GetRequiredService<IAmazonS3>().PutObjectAsync(new PutObjectRequest { BucketName = "documents", Key = key, ContentBody = "подмена" }, Ct);
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync(services, id));
    }

    [Fact]
    public async Task J10_R6_migration_is_repeatable_verified_and_files_stay_readable_all_the_way()
    {
        var ids = new List<Guid>();
        await using (var old = Services(s3: false))
            for (var i = 0; i < 120; i++) ids.Add(await AddAsync(old, $"файл {i}"));
        await using var services = Services();
        Assert.Equal("файл 0", await ReadAsync(services, ids[0])); // ещё в БД — уже читается
        await using (var scope = services.CreateAsyncScope())
        {
            var migration = scope.ServiceProvider.GetRequiredService<DocumentMigration>();
            Assert.Equal(120, await migration.CopyAsync(Ct));
            Assert.Equal(0, await migration.CopyAsync(Ct)); // повтор ничего не копирует
            Assert.Equal((120, 0), await migration.VerifyAndDeleteAsync(false, Ct));
            Assert.Equal((120, 120), await migration.VerifyAndDeleteAsync(true, Ct));
        }
        Assert.Equal("файл 119", await ReadAsync(services, ids[119]));
    }

    [Fact]
    public async Task J10_parallel_uploads_do_not_mix()
    {
        await using var services = Services();
        var ids = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => AddAsync(services, $"текст {i}")));
        for (var i = 0; i < ids.Length; i++) Assert.Equal($"текст {i}", await ReadAsync(services, ids[i]));
    }

    [Fact]
    public async Task J10_R8_retention_reports_first_and_deletes_only_when_told()
    {
        await using var report = postgres.CreateServices(_clock);
        var old = new AlfaVovremya.Application.Notifications.Notification(AlfaVovremya.Application.Notifications.RecipientRole.Bank, null, "Старое", "текст", DateTimeOffset.UtcNow.AddDays(-400));
        await using (var scope = report.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Notifications.Add(old);
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal(1, (await ActivatorUtilities.CreateInstance<DataRetentionJob>(report).RunAsync(Ct))[0].Rows);
        Assert.Equal(1, (await ActivatorUtilities.CreateInstance<DataRetentionJob>(report).RunAsync(Ct))[0].Rows); // отчёт ничего не удалил
        await using var delete = postgres.CreateServices(_clock, settings: new Dictionary<string, string?> { ["Retention:Delete"] = "true" });
        await ActivatorUtilities.CreateInstance<DataRetentionJob>(delete).RunAsync(Ct);
        Assert.Equal(0, (await ActivatorUtilities.CreateInstance<DataRetentionJob>(report).RunAsync(Ct))[0].Rows);
    }

    [Fact]
    public async Task J10_R8_old_closed_snapshot_goes_to_archive_with_hash_and_stays_readable()
    {
        var (old, fresh) = (await RejectedAsync(DateTimeOffset.UtcNow.AddDays(-400)), await RejectedAsync(DateTimeOffset.UtcNow));
        await using var report = Services();
        Assert.Equal(1, (await ActivatorUtilities.CreateInstance<DataRetentionJob>(report).RunAsync(Ct)).Single(l => l.Data.StartsWith("снимки", StringComparison.Ordinal)).Rows);
        Assert.NotNull(await SnapshotInDbAsync(report, old)); // режим отчёта ничего не тронул

        await using var apply = postgres.CreateServices(_clock, settings: new Dictionary<string, string?>(Settings) { ["Retention:Delete"] = "true" });
        Assert.Equal(1, (await ActivatorUtilities.CreateInstance<DataRetentionJob>(apply).RunAsync(Ct)).Single(l => l.Data.StartsWith("снимки", StringComparison.Ordinal)).Rows);
        Assert.Null(await SnapshotInDbAsync(apply, old));
        Assert.NotNull(await SnapshotInDbAsync(apply, fresh)); // моложе срока — в базе

        await using var scope = apply.CreateAsyncScope();
        var archive = scope.ServiceProvider.GetRequiredService<ISnapshotArchive>();
        Assert.Equal(SeedPersonas.Get("coffee").Inn, (await archive.FindAsync(old, Ct))!.Registration.Inn);
        Assert.Null(await archive.FindAsync(fresh, Ct));

        // Уборка файлов-сирот архив не трогает; подменённый снимок не отдаём
        _clock.Now = _clock.Now.AddDays(3);
        Assert.Equal(0, await ActivatorUtilities.CreateInstance<DocumentSweepHandler>(scope.ServiceProvider).SweepAsync(Ct));
        await apply.GetRequiredService<IAmazonS3>().PutObjectAsync(new PutObjectRequest { BucketName = "documents", Key = ArchivedSnapshot.KeyFor(old), ContentBody = "{}" }, Ct);
        await Assert.ThrowsAsync<InvalidDataException>(() => archive.FindAsync(old, Ct));
    }

    [Fact]
    public async Task J10_R9_backup_restores_every_file_and_refuses_a_damaged_copy()
    {
        await using var services = Services();
        var ids = new List<Guid>();
        for (var i = 0; i < 10; i++) ids.Add(await AddAsync(services, $"файл {i}"));
        var folder = Directory.CreateTempSubdirectory("alfa-backup").FullName;
        try
        {
            await using var scope = services.CreateAsyncScope();
            var backup = scope.ServiceProvider.GetRequiredService<DocumentBackup>();
            Assert.Equal(10, (await backup.SaveAsync(folder, Ct)).Files);

            var s3 = services.GetRequiredService<IAmazonS3>();
            foreach (var item in (await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "documents" }, Ct)).S3Objects) await s3.DeleteObjectAsync("documents", item.Key, Ct);
            await Assert.ThrowsAnyAsync<Exception>(() => ReadAsync(services, ids[0]));
            Assert.Equal(10, (await backup.RestoreAsync(folder, Ct)).Files);
            for (var i = 0; i < ids.Count; i++) Assert.Equal($"файл {i}", await ReadAsync(services, ids[i]));

            await File.WriteAllTextAsync(Directory.GetFiles(Path.Combine(folder, "documents"), "*", SearchOption.AllDirectories)[0], "порча", Ct);
            await Assert.ThrowsAsync<InvalidDataException>(() => backup.RestoreAsync(folder, Ct));
            await File.WriteAllTextAsync(Path.Combine(folder, "manifest.json"), """[{"key":"../../etc/passwd","sha256":"0","sizeBytes":1,"contentType":"x"}]""", Ct);
            await Assert.ThrowsAsync<InvalidDataException>(() => backup.RestoreAsync(folder, Ct));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Отказанная заявка со снимком; updatedAt — когда закрыта.</summary>
    private async Task<Guid> RejectedAsync(DateTimeOffset updatedAt)
    {
        await using var services = Services();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = await OutboxWorkerTests.SubmitAsync(services, "coffee", AlfaVovremya.Domain.Products.ProductCode.Express, 800_000, 24, Guid.NewGuid().ToString());
        var json = System.Text.Json.JsonSerializer.Serialize(SeedPersonas.Get("coffee").Snapshot(updatedAt), AlfaVovremya.Infrastructure.Json.Options);
        await db.Database.ExecuteSqlAsync($"UPDATE loan_applications SET \"Status\" = 'Rejected', \"UpdatedAt\" = {updatedAt}, \"Snapshot\" = {json}::jsonb WHERE \"Id\" = {id}", Ct);
        return id;
    }

    private static async Task<string?> SnapshotInDbAsync(IServiceProvider services, Guid id)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.SqlQuery<string?>($"SELECT \"Snapshot\"::text AS \"Value\" FROM loan_applications WHERE \"Id\" = {id}").SingleAsync(Ct);
    }
}
