using System.Security.Cryptography;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Infrastructure.Persistence;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Documents;

/// <summary>Перенос файлов из БД в хранилище (J10-R6): пачками, повторяемо, со сверкой хеша. Удаление из БД — отдельным шагом.</summary>
public sealed class DocumentMigration(AppDbContext db, S3DocumentStore store, IAmazonS3 s3, IOptions<DocumentStoreOptions> options, ILogger<DocumentMigration> logger)
{
    private const int Batch = 50;

    public sealed record Report(int Copied, int Verified, int Deleted);

    /// <returns>Сколько скопировано; уже перенесённое второй раз не копируется.</returns>
    public async Task<int> CopyAsync(CancellationToken ct)
    {
        var copied = 0;
        while (true)
        {
            var batch = await db.DocumentContents.Where(c => !db.DocumentObjects.Any(o => o.Id == c.Id && o.Key != null)).OrderBy(c => c.Id).Take(Batch).AsNoTracking().ToListAsync(ct);
            if (batch.Count == 0) return copied;
            foreach (var file in batch)
            {
                var key = DocumentObject.KeyFor(file.ApplicationId, file.Id);
                var hash = Convert.ToHexStringLower(SHA256.HashData(file.Content));
                if (hash != file.Sha256) throw new InvalidDataException($"Файл {file.Id} в БД не совпадает со своим хешем — перенос остановлен");
                using var content = new MemoryStream(file.Content, writable: false);
                var row = await db.DocumentObjects.FirstOrDefaultAsync(o => o.Id == file.Id, ct);
                if (row is null) db.DocumentObjects.Add(row = new DocumentObject { Id = file.Id, ApplicationId = file.ApplicationId, Sha256 = hash, SizeBytes = file.Content.LongLength, StoredAt = file.StoredAt });
                await S3DocumentStore.PutAsync(s3, options.Value.Bucket, key, content, row.ContentType, hash, ct);
                row.Key = key;
                copied++;
            }
            await db.SaveChangesAsync(ct); // прервали — следующий запуск продолжит с этого места
            db.ChangeTracker.Clear();
            logger.LogInformation("Перенос документов: {Copied}", copied);
        }
    }

    public async Task<int> RestoreAsync(CancellationToken ct)
    {
        var restored = 0;
        while (true)
        {
            var rows = await db.DocumentObjects.AsNoTracking()
                .Where(o => o.Key != null && !db.DocumentContents.Any(c => c.Id == o.Id))
                .OrderBy(o => o.Id).Take(Batch).ToListAsync(ct);
            if (rows.Count == 0) return restored;
            foreach (var row in rows)
            {
                using var content = await store.OpenObjectAsync(row.Id, ct)
                    ?? throw new InvalidDataException($"Документ {row.Id} исчез во время восстановления");
                if (content.Length != row.SizeBytes) throw new InvalidDataException("Размер файла отличается от сохранённого");
                var bytes = new Npgsql.NpgsqlParameter("bytes", NpgsqlTypes.NpgsqlDbType.Bytea) { Value = content };
                restored += await db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO document_contents ("Id","ApplicationId","Content","Sha256","StoredAt")
                    SELECT "Id","ApplicationId",@bytes,"Sha256","StoredAt" FROM document_objects
                    WHERE "Id" = @id AND "Sha256" = @hash ON CONFLICT ("Id") DO NOTHING
                    """, [bytes, new Npgsql.NpgsqlParameter("id", row.Id), new Npgsql.NpgsqlParameter("hash", row.Sha256)], ct);
            }
        }
    }

    /// <summary>Сверить перенесённое с хранилищем и удалить из БД только совпавшее.</summary>
    public async Task<(int Verified, int Deleted)> VerifyAndDeleteAsync(bool delete, CancellationToken ct)
    {
        var (verified, deleted) = (0, 0);
        var moved = await db.DocumentObjects.Where(o => o.Key != null && db.DocumentContents.Any(c => c.Id == o.Id)).AsNoTracking().ToListAsync(ct);
        foreach (var row in moved)
        {
            using var response = await s3.GetObjectAsync(options.Value.Bucket, row.Key, ct);
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(response.ResponseStream, ct));
            if (hash != row.Sha256) throw new InvalidDataException($"Файл {row.Id} в хранилище не совпадает с хешем — удаление остановлено");
            verified++;
            if (delete) deleted += await db.DocumentContents.Where(c => c.Id == row.Id).ExecuteDeleteAsync(ct);
        }
        return (verified, deleted);
    }
}

/// <summary>Файлы-сироты: загружены, но запись в БД не состоялась. Старше суток — удаляем (J10-R4). Задание — раз в сутки.</summary>
public sealed class DocumentSweepHandler(AppDbContext db, IAmazonS3 s3, IOptions<DocumentStoreOptions> options, TimeProvider clock, ILogger<DocumentSweepHandler> logger) : IOutboxHandler
{
    public static readonly TimeSpan OrphanAge = TimeSpan.FromHours(24);

    public OutboxKind Kind => OutboxKind.DocumentSweep;

    public async Task<StepResult> HandleAsync(OutboxWork work, CancellationToken ct)
    {
        if (!options.Value.UseS3) return StepResult.Skipped;
        try
        {
            var deleted = await SweepAsync(ct);
            if (deleted > 0) logger.LogInformation("Удалено файлов без записи: {Deleted}", deleted);
            return StepResult.Finished;
        }
        catch (Exception ex) when (S3DocumentStore.Unavailable(ex))
        {
            return StepResult.RetryLater;
        }
    }

    internal async Task<int> SweepAsync(CancellationToken ct)
    {
        var deleted = 0;
        string? token = null;
        do
        {
            var page = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = options.Value.Bucket, Prefix = "documents/", ContinuationToken = token }, ct);
            foreach (var item in page.S3Objects ?? [])
            {
                if (item.LastModified is not { } at || clock.GetUtcNow() - new DateTimeOffset(at.ToUniversalTime()) < OrphanAge) continue;
                if (await db.DocumentObjects.AnyAsync(o => o.Key == item.Key, ct)) continue;
                await s3.DeleteObjectAsync(options.Value.Bucket, item.Key, ct);
                deleted++;
            }
            token = page.IsTruncated == true ? page.NextContinuationToken : null;
        }
        while (token is not null);
        return deleted;
    }

    public Task DeadLetteredAsync(OutboxWork work, bool sourceUnavailable, CancellationToken ct)
    {
        logger.LogError("Уборка файлов не удалась, повторы исчерпаны");
        return Task.CompletedTask;
    }
}

/// <summary>Хранилище недоступно — Degraded: заявки без файлов работают (J10-R7).</summary>
public sealed class DocumentStoreHealthCheck(IServiceProvider services, IOptions<DocumentStoreOptions> options) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        if (!options.Value.UseS3) return HealthCheckResult.Healthy("файлы в PostgreSQL");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            var s3 = (IAmazonS3)services.GetService(typeof(IAmazonS3))!;
            await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = options.Value.Bucket, MaxKeys = 1 }, timeout.Token);
            return HealthCheckResult.Healthy("хранилище отвечает");
        }
        catch (Exception ex)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, "хранилище документов недоступно: " + ex.Message);
        }
    }
}
