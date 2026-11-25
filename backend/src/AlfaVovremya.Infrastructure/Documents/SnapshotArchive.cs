using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AlfaVovremya.Application;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Infrastructure.Persistence;
using Amazon.S3;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Documents;

/// <summary>Снимок источников, вынесенный из БД: где лежит и чем проверить.</summary>
public sealed class ArchivedSnapshot
{
    public Guid ApplicationId { get; set; }
    public string Key { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTimeOffset ArchivedAt { get; set; }

    // Вне «documents/»: уборка файлов-сирот архив не трогает. Имени и ИНН в ключе нет
    public static string KeyFor(Guid applicationId) => $"archive/snapshots/{applicationId:N}.json";
}

/// <summary>
/// Снимки закрытых заявок старше срока — в хранилище с хешем (J10-R8). Решение остаётся воспроизводимым: аналитик открывает снимок из архива.
/// Из БД снимок уходит только после того, как записанное прочитано обратно и совпало.
/// </summary>
public sealed class SnapshotArchive(AppDbContext db, IServiceProvider services, IOptions<DocumentStoreOptions> options, TimeProvider clock) : ISnapshotArchive
{
    private const int Batch = 100;

    /// <summary>Заявка закрыта: отказ, отмена или выданный по ней кредит погашен. Снимок живого кредита нужен сигналам и траншам.</summary>
    public IQueryable<LoanApplication> Candidates(DateTimeOffset before) => db.Applications.Where(a => a.Snapshot != null && a.UpdatedAt < before
        && (a.Status == ApplicationStatus.Rejected || a.Status == ApplicationStatus.Cancelled
            || a.Status == ApplicationStatus.Disbursed && db.Loans.Any(l => l.ApplicationId == a.Id) && db.Loans.All(l => l.ApplicationId != a.Id || l.Status == LoanStatus.Closed)));

    /// <returns>Сколько снимков перенесено.</returns>
    public async Task<int> RunAsync(DateTimeOffset before, CancellationToken ct)
    {
        if (!options.Value.UseS3) return 0;
        var s3 = S3;
        var moved = 0;
        while (true)
        {
            var ids = await Candidates(before).OrderBy(a => a.Id).Select(a => a.Id).Take(Batch).ToListAsync(ct);
            if (ids.Count == 0) return moved;
            foreach (var id in ids)
            {
                var json = await db.Database.SqlQuery<string>($"SELECT \"Snapshot\"::text AS \"Value\" FROM loan_applications WHERE \"Id\" = {id}").SingleAsync(ct);
                var bytes = Encoding.UTF8.GetBytes(json);
                var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
                var key = ArchivedSnapshot.KeyFor(id);
                using (var content = new MemoryStream(bytes, writable: false))
                    await S3DocumentStore.PutAsync(s3, options.Value.Bucket, key, content, "application/json", hash, ct);
                if (await HashOfAsync(s3, key, ct) != hash) throw new InvalidDataException($"Снимок заявки {id} в архиве не совпал с БД — перенос остановлен");
                // Запись об архиве и очистка колонки — вместе: снимок всегда есть ровно в одном месте
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await db.ArchivedSnapshots.Where(x => x.ApplicationId == id).ExecuteDeleteAsync(ct);
                db.ArchivedSnapshots.Add(new ArchivedSnapshot { ApplicationId = id, Key = key, Sha256 = hash, SizeBytes = bytes.Length, ArchivedAt = clock.GetUtcNow() });
                await db.SaveChangesAsync(ct);
                await db.Database.ExecuteSqlAsync($"UPDATE loan_applications SET \"Snapshot\" = NULL WHERE \"Id\" = {id}", ct);
                await tx.CommitAsync(ct);
                moved++;
            }
            db.ChangeTracker.Clear();
        }
    }

    public async Task<EnrichmentSnapshot?> FindAsync(Guid applicationId, CancellationToken ct)
    {
        var row = await db.ArchivedSnapshots.AsNoTracking().FirstOrDefaultAsync(x => x.ApplicationId == applicationId, ct);
        if (row is null || !options.Value.UseS3) return null;
        try
        {
            using var response = await S3.GetObjectAsync(options.Value.Bucket, row.Key, ct);
            using var copy = new MemoryStream();
            await response.ResponseStream.CopyToAsync(copy, ct);
            var bytes = copy.ToArray();
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != row.Sha256) throw new InvalidDataException($"Снимок заявки {applicationId} в архиве повреждён");
            return JsonSerializer.Deserialize<EnrichmentSnapshot>(bytes, Json.Options);
        }
        catch (Exception ex) when (S3DocumentStore.Unavailable(ex))
        {
            throw new ExternalSourceUnavailableException("Архив снимков", ex);
        }
    }

    private IAmazonS3 S3 => (IAmazonS3)services.GetService(typeof(IAmazonS3))!;

    private async Task<string> HashOfAsync(IAmazonS3 s3, string key, CancellationToken ct)
    {
        using var response = await s3.GetObjectAsync(options.Value.Bucket, key, ct);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(response.ResponseStream, ct));
    }
}
