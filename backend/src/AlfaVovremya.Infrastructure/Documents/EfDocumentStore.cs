using System.Security.Cryptography;
using AlfaVovremya.Application;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Infrastructure.Documents;

/// <summary>Файлы в PostgreSQL (bytea). Режим по умолчанию для тестов и запуска без хранилища; на стенде — <see cref="S3DocumentStore"/>.</summary>
public sealed class EfDocumentStore(AppDbContext db, TimeProvider clock, S3DocumentStore? migratedFiles = null) : IDocumentStore
{
    public Task AddAsync(Guid applicationId, Guid documentId, Stream content, string contentType, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        content.CopyTo(buffer);
        var bytes = buffer.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        db.DocumentContents.Add(new StoredDocument { Id = documentId, ApplicationId = applicationId, Content = bytes, Sha256 = hash, StoredAt = clock.GetUtcNow() });
        db.DocumentObjects.Add(new DocumentObject { Id = documentId, ApplicationId = applicationId, Sha256 = hash, SizeBytes = bytes.LongLength, ContentType = contentType, StoredAt = clock.GetUtcNow() });
        return Task.CompletedTask;
    }

    public async Task<Stream?> OpenAsync(Guid documentId, CancellationToken ct)
    {
        var bytes = await db.DocumentContents.Where(d => d.Id == documentId).Select(d => d.Content).FirstOrDefaultAsync(ct);
        if (bytes is not null) return new MemoryStream(bytes, writable: false);
        return migratedFiles is null ? null : await migratedFiles.OpenObjectAsync(documentId, ct);
    }
}
