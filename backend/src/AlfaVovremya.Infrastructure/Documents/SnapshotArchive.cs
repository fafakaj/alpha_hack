using System.Security.Cryptography;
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

public sealed class SnapshotArchive(AppDbContext db, IAmazonS3 s3, IOptions<DocumentStoreOptions> options)
{
    internal const string HashColumn = "SnapshotArchiveSha256";
    internal const string KeyColumn = "SnapshotArchiveKey";
    private const int BatchSize = 50;
    private static string Key(Guid id, string hash) => $"snapshots/{id:N}/{hash}";

    public async Task<int> RunAsync(DateTimeOffset cutoff, bool apply, CancellationToken ct)
    {
        var eligible = db.Applications.Where(a => a.UpdatedAt < cutoff && a.Snapshot != null &&
            (a.Status == ApplicationStatus.Cancelled || a.Status == ApplicationStatus.Rejected || (a.Status == ApplicationStatus.Disbursed &&
                db.Loans.Any(l => l.ApplicationId == a.Id) &&
                !db.Loans.Any(l => l.ApplicationId == a.Id && l.Status != LoanStatus.Closed))));
        if (!apply) return await eligible.CountAsync(ct);

        var moved = 0;
        while (true)
        {
            var rows = await eligible.OrderBy(a => a.Id).Take(BatchSize)
                .Select(a => new { a.Id, a.Version, a.Snapshot }).ToListAsync(ct);
            if (rows.Count == 0) return moved;
            foreach (var row in rows)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(row.Snapshot, Json.Options);
                var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
                using var stream = new MemoryStream(bytes, writable: false);
                await S3DocumentStore.PutAsync(s3, options.Value.Bucket, Key(row.Id, hash), stream, "application/json", hash, ct);
                await ReadAsync(row.Id, hash, null, ct);
                // Проверенный объект уже доступен. Одна команда меняет снимок и ссылку только для прежней версии.
                moved += await eligible.Where(a => a.Id == row.Id && a.Version == row.Version)
                    .ExecuteUpdateAsync(update => update.SetProperty(a => a.Snapshot, (EnrichmentSnapshot?)null)
                        .SetProperty(a => EF.Property<string?>(a, HashColumn), hash), ct);
            }
        }
    }

    public async Task<int> RestoreAsync(CancellationToken ct)
    {
        var archived = db.Applications.Where(a => EF.Property<string?>(a, HashColumn) != null);
        var restored = 0;
        while (true)
        {
            var rows = await archived.OrderBy(a => a.Id).Take(BatchSize)
                .Select(a => new { a.Id, Hash = EF.Property<string>(a, HashColumn), Key = EF.Property<string?>(a, KeyColumn) }).ToListAsync(ct);
            if (rows.Count == 0) return restored;
            foreach (var row in rows)
            {
                var snapshot = await ReadAsync(row.Id, row.Hash, row.Key, ct);
                restored += await archived.Where(a => a.Id == row.Id && EF.Property<string>(a, HashColumn) == row.Hash)
                    .ExecuteUpdateAsync(update => update.SetProperty(a => a.Snapshot, snapshot)
                        .SetProperty(a => EF.Property<string?>(a, HashColumn), (string?)null)
                        .SetProperty(a => EF.Property<string?>(a, KeyColumn), (string?)null), ct);
            }
        }
    }

    internal async Task<EnrichmentSnapshot> ReadAsync(Guid id, string hash, string? storedKey, CancellationToken ct)
    {
        try
        {
            using var response = await s3.GetObjectAsync(options.Value.Bucket, storedKey ?? Key(id, hash), ct);
            using var content = new MemoryStream();
            await response.ResponseStream.CopyToAsync(content, ct);
            var bytes = content.ToArray();
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != hash)
                throw new InvalidDataException("Контрольная сумма снимка не совпала");
            return JsonSerializer.Deserialize<EnrichmentSnapshot>(bytes, Json.Options)
                ?? throw new InvalidDataException("Архивный снимок пуст");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (S3DocumentStore.Unavailable(ex) ||
            ex is AmazonS3Exception or InvalidDataException or JsonException))
        {
            throw new ExternalSourceUnavailableException("Архив снимков", ex);
        }
    }
}
