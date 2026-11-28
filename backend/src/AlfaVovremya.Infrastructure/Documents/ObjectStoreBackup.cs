using System.Security.Cryptography;
using System.Text.Json;
using AlfaVovremya.Infrastructure.Persistence;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Documents;

public sealed class ObjectStoreBackup(IAmazonS3 s3, IOptions<DocumentStoreOptions> options)
{
    private string Bucket => options.Value.Bucket;
    private sealed record Entry(string Key, long Bytes, string Sha256, string? ContentType, Dictionary<string, string> Metadata);
    private sealed record Manifest(int Version, List<Entry> Objects);

    public async Task BackupAsync(string directory, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("Каталог копии должен быть пустым");
        // Reserve the destination even if two operators picked the same initially empty directory.
        await using var partial = new FileStream(Path.Combine(directory, "manifest.partial"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var before = await InventoryAsync(ct);
        if (!before.ContainsKey(S3StateSession.Key)) throw new InvalidDataException("В бакете нет состояния приложения");
        var entries = new List<Entry>();
        foreach (var (key, etag) in before)
        {
            using var response = await s3.GetObjectAsync(new GetObjectRequest { BucketName = Bucket, Key = key, EtagToMatch = etag }, ct);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var file = new FileStream(ObjectFile(directory, entries.Count), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            int count;
            while ((count = await response.ResponseStream.ReadAsync(buffer, ct)) > 0)
            {
                digest.AppendData(buffer, 0, count);
                await file.WriteAsync(buffer.AsMemory(0, count), ct);
            }
            if (file.Length != response.ContentLength) throw new InvalidDataException("Неполный объект S3");
            entries.Add(new(key, file.Length, Convert.ToHexStringLower(digest.GetHashAndReset()), response.Headers.ContentType,
                response.Metadata.Keys.ToDictionary(k => k, k => response.Metadata[k])));
        }
        if (!before.SequenceEqual(await InventoryAsync(ct))) throw new IOException("Бакет изменился во время копирования");
        await JsonSerializer.SerializeAsync(partial, new Manifest(1, entries), cancellationToken: ct);
        await partial.FlushAsync(ct);
        File.Move(partial.Name, Path.Combine(directory, "manifest.json"));
    }

    public async Task RestoreAsync(string directory, CancellationToken ct)
    {
        await using var manifestFile = File.OpenRead(Path.Combine(directory, "manifest.json"));
        var manifest = await JsonSerializer.DeserializeAsync<Manifest>(manifestFile, cancellationToken: ct);
        if (manifest is not { Version: 1 } || manifest.Objects.Count(e => e.Key == S3StateSession.Key) != 1 ||
            manifest.Objects.Select(e => e.Key).Distinct().Count() != manifest.Objects.Count)
            throw new InvalidDataException("Некорректный манифест копии");
        var existing = await InventoryAsync(ct);
        if (existing.Count != 0) throw new InvalidOperationException("Для восстановления нужен отдельный пустой бакет");
        var entries = manifest.Objects.Select((entry, i) => (entry, path: ObjectFile(directory, i))).ToList();
        foreach (var (entry, path) in entries)
        {
            await using var file = File.OpenRead(path);
            if (file.Length != entry.Bytes || Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct)) != entry.Sha256)
                throw new InvalidDataException($"Нарушена контрольная сумма файла {Path.GetFileName(path)}");
        }
        // Publishing the state last prevents opening applications with missing files or missing key records.
        foreach (var (entry, path) in entries.OrderBy(x => x.entry.Key == S3StateSession.Key))
        {
            await using var file = File.OpenRead(path);
            var request = new PutObjectRequest { BucketName = Bucket, Key = entry.Key, ContentType = entry.ContentType,
                InputStream = file, AutoCloseStream = false, UseChunkEncoding = false, IfNoneMatch = "*" };
            foreach (var (k, v) in entry.Metadata) request.Metadata.Add(k, v);
            await s3.PutObjectAsync(request, ct);
            using var copy = await s3.GetObjectAsync(Bucket, entry.Key, ct);
            if (Convert.ToHexStringLower(await SHA256.HashDataAsync(copy.ResponseStream, ct)) != entry.Sha256)
                throw new InvalidDataException("Восстановленный объект отличается от копии");
        }
    }

    private static string ObjectFile(string directory, int index) => Path.Combine(directory, $"{index:D10}.bin");

    private async Task<SortedDictionary<string, string>> InventoryAsync(CancellationToken ct)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        string? token = null;
        do
        {
            var page = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = Bucket, ContinuationToken = token }, ct);
            foreach (var obj in page.S3Objects ?? []) result.Add(obj.Key, obj.ETag);
            token = page.IsTruncated == true ? page.NextContinuationToken : null;
        } while (token is not null);
        return result;
    }
}
