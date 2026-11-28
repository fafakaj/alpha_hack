using System.Net;
using System.Security.Cryptography;
using AlfaVovremya.Application;
using AlfaVovremya.Infrastructure.Documents;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Persistence;

/// <summary>Share only verified, committed revisions across scopes. Each writer works on its own copy.</summary>
public sealed class S3StateCache(IAmazonS3 s3, IOptions<DocumentStoreOptions> options) : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("alfa-s3-cache-");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _etag;
    private string? _hash;

    internal async Task<(string ETag, string Hash)> CopyCurrentAsync(string destination, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var cached = Path.Combine(_directory.FullName, "verified");
            try
            {
                using var response = await s3.GetObjectAsync(new GetObjectRequest
                {
                    BucketName = options.Value.Bucket, Key = S3StateSession.Key, EtagToNotMatch = _etag,
                }, ct);
                var staging = cached + ".download";
                await using (var stream = File.Create(staging)) await response.ResponseStream.CopyToAsync(stream, ct);
                string hash;
                await using (var file = File.OpenRead(staging)) hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
                if (hash != response.Metadata["sha256"]) throw new InvalidDataException("Повреждено состояние приложения в S3");
                File.Move(staging, cached, overwrite: true);
                _hash = hash;
                _etag = response.ETag;
            }
            catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotModified && _etag is not null) { }
            catch (Exception ex) when (!ct.IsCancellationRequested && (ex is AmazonS3Exception || S3DocumentStore.Unavailable(ex)))
            {
                throw new ExternalSourceUnavailableException("Хранилище состояния S3", ex);
            }
            File.Copy(cached, destination, overwrite: true);
            return (_etag!, _hash!);
        }
        finally { _gate.Release(); }
    }

    public void Dispose()
    {
        _directory.Delete(recursive: true);
        _gate.Dispose();
    }
}
