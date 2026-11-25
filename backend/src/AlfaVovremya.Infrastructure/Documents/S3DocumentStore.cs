using System.Net;
using System.Security.Cryptography;
using AlfaVovremya.Application;
using AlfaVovremya.Infrastructure.Persistence;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Documents;

public sealed class DocumentStoreOptions
{
    public const string Section = "Documents";

    /// <summary>postgres или s3: откат на прежнее хранилище — этим переключателем.</summary>
    public string Store { get; set; } = "postgres";

    public string ServiceUrl { get; set; } = "http://storage:8333";
    public string Bucket { get; set; } = "documents";
    public string AccessKey { get; set; } = "";
    public string SecretKey { get; set; } = "";

    public bool UseS3 => string.Equals(Store, "s3", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Метаданные файла: ключ в хранилище, хеш, размер, тип. Имени файла и ИНН в ключе нет. Key пустой — содержимое в БД.</summary>
public sealed class DocumentObject
{
    public Guid Id { get; set; }
    public Guid ApplicationId { get; set; }
    public string? Key { get; set; }
    public string Sha256 { get; set; } = "";
    public long SizeBytes { get; set; }
    public string ContentType { get; set; } = "application/octet-stream";
    public DateTimeOffset StoredAt { get; set; }

    public static string KeyFor(Guid applicationId, Guid documentId) => $"documents/{applicationId:N}/{documentId:N}";
}

/// <summary>
/// Файлы в S3-совместимом хранилище. Порядок (J10-R4): проверка → загрузка → запись в БД → видно. Сбой загрузки — 503, заявка не изменилась;
/// сбой записи — файл-сирота, его уберёт <see cref="DocumentSweepHandler"/>. Наружу — только через API: ссылок нет, бакет закрыт.
/// Чтение понимает оба места: во время переноса часть файлов ещё в БД.
/// </summary>
public sealed class S3DocumentStore(AppDbContext db, IAmazonS3 s3, IOptions<DocumentStoreOptions> options, TimeProvider clock) : IDocumentStore
{
    public async Task AddAsync(Guid applicationId, Guid documentId, Stream content, string contentType, CancellationToken ct)
    {
        // The hash must be known before PUT. Buffer a forward-only input on disk so the SDK can retry.
        await using var staged = !content.CanSeek || content.Position != 0 ? TemporaryFile() : null;
        if (staged is not null)
        {
            await content.CopyToAsync(staged, ct);
            staged.Position = 0;
            content = staged;
        }
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(content, ct));
        content.Position = 0;
        var key = DocumentObject.KeyFor(applicationId, documentId);
        await PutAsync(s3, options.Value.Bucket, key, content, contentType, hash, ct);
        db.DocumentObjects.Add(new DocumentObject { Id = documentId, ApplicationId = applicationId, Key = key, Sha256 = hash, SizeBytes = content.Length, ContentType = contentType, StoredAt = clock.GetUtcNow() });
    }

    public async Task<Stream?> OpenAsync(Guid documentId, CancellationToken ct)
    {
        return await OpenObjectAsync(documentId, ct) ?? await new EfDocumentStore(db, clock).OpenAsync(documentId, ct);
    }

    internal async Task<Stream?> OpenObjectAsync(Guid documentId, CancellationToken ct)
    {
        var stored = await db.DocumentObjects.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, ct);
        if (stored is not { Key: { } key }) return null;
        var copy = TemporaryFile();
        try
        {
            using var response = await s3.GetObjectAsync(options.Value.Bucket, key, ct);
            await response.ResponseStream.CopyToAsync(copy, ct);
            copy.Position = 0;
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(copy, ct));
            if (hash != stored.Sha256)
                throw new InvalidDataException($"Документ {documentId} не совпадает с хешем при загрузке");
            copy.Position = 0;
            return copy;
        }
        catch (Exception ex)
        {
            await copy.DisposeAsync();
            if (!ct.IsCancellationRequested && ex is not InvalidDataException && Unavailable(ex))
                throw new ExternalSourceUnavailableException("Хранилище документов", ex);
            throw;
        }
    }

    private static FileStream TemporaryFile() => new(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite,
        FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);

    internal static async Task PutAsync(IAmazonS3 s3, string bucket, string key, Stream content, string contentType, string sha256, CancellationToken ct)
    {
        try
        {
            var request = new PutObjectRequest { BucketName = bucket, Key = key, InputStream = content, ContentType = contentType, AutoCloseStream = false, DisablePayloadSigning = false, UseChunkEncoding = false };
            request.Metadata.Add("sha256", sha256);
            await s3.PutObjectAsync(request, ct);
        }
        catch (Exception ex) when (Unavailable(ex))
        {
            throw new ExternalSourceUnavailableException("Хранилище документов", ex);
        }
    }

    internal static bool Unavailable(Exception ex) =>
        ex is AmazonServiceException service ? service.StatusCode is >= HttpStatusCode.InternalServerError or 0 || service.ErrorCode == "NoSuchBucket"
            : ex is AmazonClientException or HttpRequestException or TaskCanceledException or IOException;
}
