using System.Security.Cryptography;
using System.Text.Json;
using AlfaVovremya.Infrastructure.Persistence;
using Amazon.S3;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Documents;

/// <summary>
/// Резервная копия файлов хранилища (J10-R9): всё, на что ссылается БД, плюс опись с хешами. Копия без описи или с чужим хешем не восстанавливается.
/// БД копируют рядом (pg_dump): scripts/backup.py делает обе копии подряд, сначала БД — файл без записи безвреден, запись без файла — нет.
/// </summary>
public sealed class DocumentBackup(AppDbContext db, IAmazonS3 s3, IOptions<DocumentStoreOptions> options)
{
    public sealed record Entry(string Key, string Sha256, long SizeBytes, string ContentType);

    private const string Manifest = "manifest.json";

    public async Task<(int Files, long Bytes)> SaveAsync(string folder, CancellationToken ct)
    {
        var entries = await EntriesAsync(ct);
        foreach (var e in entries)
        {
            var path = PathOf(folder, e.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var response = await s3.GetObjectAsync(options.Value.Bucket, e.Key, ct);
            await using (var file = File.Create(path)) await response.ResponseStream.CopyToAsync(file, ct);
            await EnsureAsync(path, e, ct);
        }
        await File.WriteAllTextAsync(Path.Combine(folder, Manifest), JsonSerializer.Serialize(entries, Json.Options), ct);
        return (entries.Count, entries.Sum(e => e.SizeBytes));
    }

    public async Task<(int Files, long Bytes)> RestoreAsync(string folder, CancellationToken ct)
    {
        var entries = JsonSerializer.Deserialize<List<Entry>>(await File.ReadAllTextAsync(Path.Combine(folder, Manifest), ct), Json.Options) ?? throw new InvalidDataException("В копии нет описи файлов");
        // Сначала проверяем всю копию: испорченная не должна заменить хранилище наполовину
        foreach (var e in entries) await EnsureAsync(PathOf(folder, e.Key), e, ct);
        foreach (var e in entries)
        {
            await using var content = File.OpenRead(PathOf(folder, e.Key));
            await S3DocumentStore.PutAsync(s3, options.Value.Bucket, e.Key, content, e.ContentType, e.Sha256, ct);
        }
        // Каждый файл, на который ссылается БД, после восстановления есть в копии
        var known = entries.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
        var lost = (await EntriesAsync(ct)).Where(e => !known.Contains(e.Key)).Select(e => e.Key).ToList();
        if (lost.Count > 0) throw new InvalidDataException($"В копии нет {lost.Count} файлов, на которые ссылается база: {lost[0]}");
        return (entries.Count, entries.Sum(e => e.SizeBytes));
    }

    private async Task<List<Entry>> EntriesAsync(CancellationToken ct)
    {
        var documents = await db.DocumentObjects.AsNoTracking().Where(d => d.Key != null).Select(d => new Entry(d.Key!, d.Sha256, d.SizeBytes, d.ContentType)).ToListAsync(ct);
        var snapshots = await db.ArchivedSnapshots.AsNoTracking().Select(a => new Entry(a.Key, a.Sha256, a.SizeBytes, "application/json")).ToListAsync(ct);
        return [.. documents.Concat(snapshots).OrderBy(e => e.Key, StringComparer.Ordinal)];
    }

    private static async Task EnsureAsync(string path, Entry e, CancellationToken ct)
    {
        await using var file = File.OpenRead(path);
        if (Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct)) != e.Sha256) throw new InvalidDataException($"Файл {e.Key} не совпадает с хешем");
    }

    /// <summary>Ключ приходит и из описи копии: наружу из папки он выйти не должен.</summary>
    private static string PathOf(string folder, string key)
    {
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(root, key));
        return path.StartsWith(root, StringComparison.Ordinal) ? path : throw new InvalidDataException($"Недопустимый ключ {key}");
    }
}
