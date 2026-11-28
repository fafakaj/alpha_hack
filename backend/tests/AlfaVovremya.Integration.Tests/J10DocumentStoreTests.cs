using System.Security.Cryptography;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AlfaVovremya.Api;
using AlfaVovremya.Application;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.Infrastructure.Documents;
using AlfaVovremya.Infrastructure.Observability;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using AlfaVovremya.TestKit;
using Amazon.S3;
using Amazon.S3.Model;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using IMigrator = Microsoft.EntityFrameworkCore.Migrations.IMigrator;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>J10: файлы в S3-совместимом хранилище (SeaweedFS — тот же образ, что в docker-compose.yml).</summary>
[Collection(PostgresCollection.Name)]
public sealed class J10DocumentStoreTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Config = """{"identities":[{"name":"admin","credentials":[{"accessKey":"admin","secretKey":"admin-secret"}],"actions":["Admin","Read","Write","List"]}]}""";

    private readonly LocalSeaweed? _local = LocalSeaweed.FromEnvironment();
    private IContainer? _storage;

    private static IContainer CreateContainer() => new ContainerBuilder("chrislusf/seaweedfs:3.97")
        .WithCommand("server", "-dir=/data", "-s3", "-s3.config=/etc/s3.json", "-filer.encryptVolumeData")
        .WithResourceMapping(Encoding.UTF8.GetBytes(Config), "/etc/s3.json")
        .WithPortBinding(8333, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Start Seaweed S3 API Server"))
        .Build();

    private readonly FixedTimeProvider _clock = new(DateTimeOffset.UtcNow);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Dictionary<string, string?> Settings => new()
    {
        ["Documents:Store"] = "s3",
        ["Documents:ServiceUrl"] = _local?.Url ?? $"http://{_storage!.Hostname}:{_storage.GetMappedPublicPort(8333)}",
        ["Documents:AccessKey"] = "admin",
        ["Documents:SecretKey"] = "admin-secret",
    };

    public async ValueTask InitializeAsync()
    {
        await postgres.ResetAsync();
        if (_local is not null) await _local.StartAsync(Config, Ct);
        else
        {
            _storage = CreateContainer();
            await _storage.StartAsync(Ct);
        }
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

    public async ValueTask DisposeAsync()
    {
        if (_local is not null) await _local.DisposeAsync();
        if (_storage is not null) await _storage.DisposeAsync();
    }

    private Task StopStorageAsync() => _local?.StopAsync() ?? _storage!.StopAsync(Ct);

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
        var id = Guid.NewGuid();
        await using (var writer = services.CreateAsyncScope())
        {
            using var input = System.IO.Pipelines.PipeReader.Create(Bytes("%PDF договор")).AsStream();
            Assert.False(input.CanSeek);
            await writer.ServiceProvider.GetRequiredService<IDocumentStore>().AddAsync(Guid.NewGuid(), id, input, "application/pdf", Ct);
            await writer.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync(Ct);
        }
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
        await StopStorageAsync();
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
    public async Task J10_R6_switch_reads_already_migrated_files_and_restore_allows_an_offline_rollback()
    {
        await using var sql = Services(s3: false);
        await using var services = Services();
        var id = await AddAsync(sql, "Документ для возврата");
        await using var scope = services.CreateAsyncScope();
        var migration = scope.ServiceProvider.GetRequiredService<DocumentMigration>();
        Assert.Equal(1, await migration.CopyAsync(Ct));
        Assert.Equal((1, 1), await migration.VerifyAndDeleteAsync(true, Ct));

        var rollbackSettings = Settings;
        rollbackSettings["Documents:Store"] = "postgres";
        await using var rollback = postgres.CreateServices(_clock, settings: rollbackSettings);
        Assert.Equal("Документ для возврата", await ReadAsync(rollback, id));
        Assert.Equal(0, await Migration.MoveDocumentsAsync(services, ["--restore"], Ct));
        Assert.Equal(0, await migration.RestoreAsync(Ct));
        await StopStorageAsync();
        Assert.Equal("Документ для возврата", await ReadAsync(sql, id));
    }

    [Fact]
    public async Task J10_R6_analyst_downloads_the_original_upload_after_the_inline_copy_is_cleared()
    {
        await using var oldApi = new ApiFactory(postgres.ConnectionString);
        var inn = SeedPersonas.Get("factory").Inn;
        using var client = await oldApi.CreateClientForAsync(inn);
        var applications = $"/api/v1/companies/{inn}/applications";
        using var create = await client.PostAsJsonAsync(applications, ApiSecurityTests.OverdraftRequest(), Ct);
        create.EnsureSuccessStatusCode();
        var id = (await create.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        var bytes = Encoding.UTF8.GetBytes("%PDF-1.7\nПроверка переноса");
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new("application/pdf");
        form.Add(file, "file", "document.pdf");
        using var upload = await client.PostAsync($"{applications}/{id}/documents", form, Ct);
        upload.EnsureSuccessStatusCode();
        var result = await upload.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var documentId = result.GetProperty("documents")[0].GetProperty("id").GetGuid();

        await using var api = new ApiFactory(postgres.ConnectionString, Settings);
        using var analyst = api.CreateClient();
        analyst.DefaultRequestHeaders.Authorization = new("Bearer", await ApiSecurityTests.LoginAsync(analyst));
        var url = $"/api/v1/backoffice/applications/{id}/documents/{documentId}";
        Assert.Equal(bytes, await analyst.GetByteArrayAsync(url, Ct));
        await using var scope = api.Services.CreateAsyncScope();
        var migration = scope.ServiceProvider.GetRequiredService<DocumentMigration>();
        Assert.Equal(1, await migration.CopyAsync(Ct));
        Assert.Equal((1, 1), await migration.VerifyAndDeleteAsync(true, Ct));
        Assert.Equal(0, await migration.CopyAsync(Ct));
        Assert.Equal(bytes, await analyst.GetByteArrayAsync(url, Ct));
        using var denied = await client.GetAsync(url, Ct);
        Assert.False(denied.IsSuccessStatusCode);
    }

    [Fact]
    public async Task J10_parallel_uploads_do_not_mix()
    {
        await using var services = Services();
        var ids = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => AddAsync(services, $"текст {i}")));
        for (var i = 0; i < ids.Length; i++) Assert.Equal($"текст {i}", await ReadAsync(services, ids[i]));
    }

    private static LoanApplication ScoredApplication(DateTimeOffset at, bool close)
    {
        var persona = SeedPersonas.Get("factory");
        var application = LoanApplication.Submit(new Inn(persona.Inn), ProductCode.Overdraft, 450_000, 12, "Тест",
            false, false, new ConsentSet(true, true, true), ApplicationSource.Manual, "Клиент", null, at);
        application.StartValidation(at);
        application.CompleteValidation(persona.Account, at);
        application.CompleteEnrichment(persona.Snapshot(at), at);
        if (close)
            application.ApplyAutomaticDecision(new Decision(Outcome.Rejected, 0, RiskClass.D, [], [], 0, null, [],
                "test", DecisionMaker.Auto), at);
        return application;
    }

    [Fact]
    public async Task J10_R8_archive_keeps_the_snapshot_readable_and_only_moves_old_closed_applications()
    {
        await using var services = Services();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var archive = scope.ServiceProvider.GetRequiredService<SnapshotArchive>();
        var cutoff = _clock.GetUtcNow().AddDays(-365);
        var closed = ScoredApplication(cutoff.AddDays(-1), close: true);
        var fresh = ScoredApplication(cutoff.AddDays(1), close: true);
        var open = ScoredApplication(cutoff.AddDays(-1), close: false);
        db.AddRange(closed, fresh, open);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        Assert.Equal(1, await archive.RunAsync(cutoff, apply: false, Ct));
        Assert.Equal(3, await db.Applications.CountAsync(a => a.Snapshot != null, Ct));
        Assert.Equal(1, await archive.RunAsync(cutoff, apply: true, Ct));
        Assert.Equal(0, await archive.RunAsync(cutoff, apply: true, Ct));
        var repository = scope.ServiceProvider.GetRequiredService<ILoanApplicationRepository>();
        var restored = await repository.FindAsync(closed.Id, Ct);
        Assert.Equal(closed.Snapshot!.Registration, restored!.Snapshot!.Registration);
        Assert.Equal(3, (await repository.ListByCompanyAsync(closed.CompanyInn, Ct)).Count(a => a.Snapshot != null));
        await db.SaveChangesAsync(Ct);
        Assert.Equal(2, await db.Applications.CountAsync(a => a.Snapshot != null, Ct));

        var hash = await db.Applications.Where(a => a.Id == closed.Id)
            .Select(a => EF.Property<string>(a, SnapshotArchive.HashColumn)).SingleAsync(Ct);
        var s3 = services.GetRequiredService<IAmazonS3>();
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = "documents", Key = $"snapshots/{closed.Id:N}/{hash}", ContentBody = "{}" }, Ct);
        db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<ExternalSourceUnavailableException>(() => repository.FindAsync(closed.Id, Ct));
    }

    [Fact]
    public async Task J10_R8_archived_application_has_the_same_client_and_analyst_responses()
    {
        await using var api = new ApiFactory(postgres.ConnectionString, Settings);
        var closed = ScoredApplication(DateTimeOffset.UtcNow.AddDays(-400), close: true);
        using var client = await api.CreateClientForAsync(closed.CompanyInn);
        using var analyst = api.CreateClient();
        analyst.DefaultRequestHeaders.Authorization = new("Bearer", await ApiSecurityTests.LoginAsync(analyst));
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Applications.Add(closed);
            await db.SaveChangesAsync(Ct);
        }
        var owned = $"/api/v1/companies/{closed.CompanyInn}/applications/{closed.Id}";
        var bank = $"/api/v1/backoffice/applications/{closed.Id}";
        var beforeClient = await client.GetStringAsync(owned, Ct);
        var beforeBank = await analyst.GetStringAsync(bank, Ct);
        Assert.Equal(0, await Migration.ArchiveSnapshotsAsync(api.Services, ["--apply"], Ct));
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.True(await db.Applications.AnyAsync(a => a.Id == closed.Id && a.Snapshot == null &&
                EF.Property<string?>(a, SnapshotArchive.HashColumn) != null, Ct));
        }
        Assert.Equal(beforeClient, await client.GetStringAsync(owned, Ct));
        Assert.Equal(beforeBank, await analyst.GetStringAsync(bank, Ct));
        using var anonymous = api.CreateClient();
        using var denied = await anonymous.GetAsync(bank, Ct);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Fact]
    public async Task J10_R8_disbursement_keeps_its_snapshot_until_the_loan_closes()
    {
        await using var services = Services();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var archive = scope.ServiceProvider.GetRequiredService<SnapshotArchive>();
        var cutoff = _clock.GetUtcNow().AddDays(-365);
        var application = ScoredApplication(cutoff.AddDays(-1), close: true);
        db.Applications.Add(application);
        await db.SaveChangesAsync(Ct);
        await db.Applications.Where(a => a.Id == application.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, ApplicationStatus.Disbursed), Ct);
        Assert.Equal(0, await archive.RunAsync(cutoff, false, Ct));
        var loan = Loan.Open(application.Id, application.CompanyInn, ProductCode.Express, null,
            new Offer(450_000, 12, 0.24m, 43_000, 66_000), cutoff.AddDays(-1));
        db.Loans.Add(loan);
        await db.SaveChangesAsync(Ct);
        Assert.Equal(0, await archive.RunAsync(cutoff, true, Ct));
        await db.Loans.Where(l => l.Id == loan.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.Status, LoanStatus.Closed), Ct);
        Assert.Equal(1, await archive.RunAsync(cutoff, true, Ct));
        Assert.Equal(0, await archive.RunAsync(cutoff, true, Ct));
    }

    [Fact]
    public async Task J10_R8_migration_preserves_the_key_and_contents_of_an_existing_main_archive()
    {
        await using var services = Services();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var application = ScoredApplication(_clock.GetUtcNow().AddDays(-400), close: true);
        db.Applications.Add(application);
        await db.SaveChangesAsync(Ct);
        var key = $"archive/snapshots/{application.Id:N}.json";
        var payload = await db.Database.SqlQuery<string>(
            $"""SELECT "Snapshot"::text AS "Value" FROM loan_applications WHERE "Id" = {application.Id}""").SingleAsync(Ct);
        var json = Encoding.UTF8.GetBytes(payload);
        var hash = Convert.ToHexStringLower(SHA256.HashData(json));
        using var stream = new MemoryStream(json);
        await scope.ServiceProvider.GetRequiredService<IAmazonS3>().PutObjectAsync(
            new PutObjectRequest { BucketName = "documents", Key = key, InputStream = stream }, Ct);

        // The temporary table mirrors the published schema and is private to this connection.
        await db.Database.OpenConnectionAsync(Ct);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261125211045_ApplicationContactAgreement", Ct);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TEMP TABLE snapshot_archives ("ApplicationId" uuid PRIMARY KEY, "Key" varchar(120) NOT NULL,
                "Sha256" varchar(64) NOT NULL, "SizeBytes" bigint NOT NULL, "ArchivedAt" timestamptz NOT NULL)
            """, Ct);
        await db.Database.ExecuteSqlAsync(
            $"""INSERT INTO snapshot_archives VALUES ({application.Id}, {key}, {hash}, {json.Length}, now())""", Ct);
        await db.Database.ExecuteSqlAsync($"""UPDATE loan_applications SET "Snapshot" = NULL WHERE "Id" = {application.Id}""", Ct);
        await migrator.MigrateAsync(cancellationToken: Ct);
        db.ChangeTracker.Clear();
        var repository = scope.ServiceProvider.GetRequiredService<ILoanApplicationRepository>();
        var restored = await repository.FindAsync(application.Id, Ct);
        Assert.Equal(application.Snapshot!.Registration, restored!.Snapshot!.Registration);
        var archive = scope.ServiceProvider.GetRequiredService<SnapshotArchive>();
        Assert.Equal(1, await archive.RestoreAsync(Ct));
        Assert.Equal(0, await archive.RestoreAsync(Ct));
        Assert.True(await db.Applications.AnyAsync(a => a.Id == application.Id && a.Snapshot != null &&
            EF.Property<string?>(a, SnapshotArchive.KeyColumn) == null, Ct));
    }

    [Fact]
    public async Task J10_R8_restore_writes_verified_snapshots_back_to_postgres()
    {
        await using var services = Services();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var closed = ScoredApplication(_clock.GetUtcNow().AddDays(-400), close: true);
        db.Add(closed);
        await db.SaveChangesAsync(Ct);
        Assert.Equal(0, await Migration.ArchiveSnapshotsAsync(services, [], Ct));
        Assert.True(await db.Applications.AnyAsync(a => a.Snapshot != null, Ct));
        Assert.Equal(0, await Migration.ArchiveSnapshotsAsync(services, ["--apply"], Ct));
        Assert.False(await db.Applications.AnyAsync(a => a.Snapshot != null, Ct));
        Assert.Equal(0, await Migration.ArchiveSnapshotsAsync(services, ["--restore"], Ct));
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<SnapshotArchive>().RestoreAsync(Ct));
        await using var postgresOnly = Services(s3: false);
        await using var reader = postgresOnly.CreateAsyncScope();
        var repository = reader.ServiceProvider.GetRequiredService<ILoanApplicationRepository>();
        Assert.Equal(closed.Snapshot!.Registration, (await repository.FindAsync(closed.Id, Ct))!.Snapshot!.Registration);
    }

    [Fact]
    public async Task J10_R9_bucket_usage_counts_actual_objects_and_keeps_the_last_complete_sample()
    {
        await using var services = Services();
        var s3 = services.GetRequiredService<IAmazonS3>();
        var sampler = services.GetRequiredService<BucketUsageSampler>();
        Assert.Null(sampler.Latest);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = "documents", Key = "snapshots/test", ContentBody = "abcd" }, Ct);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = "documents", Key = "documents/test", ContentBody = "xy" }, Ct);
        await sampler.MeasureAsync(Ct);
        Assert.Equal(new BucketUsage(6, 2, _clock.GetUtcNow()), sampler.Latest);
        await StopStorageAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => sampler.MeasureAsync(Ct));
        Assert.Equal(new BucketUsage(6, 2, _clock.GetUtcNow()), sampler.Latest);
    }

    [Fact]
    public async Task J10_R8_archive_keeps_postgres_snapshot_when_upload_fails()
    {
        await using var services = Services();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var closed = ScoredApplication(_clock.GetUtcNow().AddDays(-400), close: true);
        db.Add(closed);
        await db.SaveChangesAsync(Ct);
        await StopStorageAsync();
        var archive = scope.ServiceProvider.GetRequiredService<SnapshotArchive>();
        await Assert.ThrowsAsync<ExternalSourceUnavailableException>(() => archive.RunAsync(_clock.GetUtcNow().AddDays(-365), true, Ct));
        Assert.True(await db.Applications.AnyAsync(a => a.Id == closed.Id && a.Snapshot != null, Ct));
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
}
