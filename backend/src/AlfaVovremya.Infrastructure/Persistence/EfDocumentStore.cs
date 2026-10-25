using System.Security.Cryptography;
using AlfaVovremya.Application;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Infrastructure.Persistence;

/// <summary>Файлы документов в PostgreSQL (bytea) рядом с заявкой. В целевом решении — объектное хранилище (S3/MinIO) с тем же портом.</summary>
public sealed class EfDocumentStore(AppDbContext db, TimeProvider clock) : IDocumentStore
{
    public void Add(Guid applicationId, Guid documentId, byte[] content) =>
        db.DocumentContents.Add(new StoredDocument
        {
            Id = documentId,
            ApplicationId = applicationId,
            Content = content,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(content)),
            StoredAt = clock.GetUtcNow(),
        });

    public async Task<byte[]?> GetAsync(Guid documentId, CancellationToken ct) =>
        await db.DocumentContents.Where(d => d.Id == documentId).Select(d => d.Content).FirstOrDefaultAsync(ct);
}
