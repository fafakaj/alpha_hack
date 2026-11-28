using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using AlfaVovremya.Infrastructure.Documents;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Persistence;

/// <summary>Each key or revocation is immutable. Concurrent replicas can append independently.</summary>
public sealed class S3XmlRepository(IAmazonS3 s3, IOptions<DocumentStoreOptions> options) : IXmlRepository
{
    private const string Prefix = "system/data-protection/";
    private string Bucket => options.Value.Bucket;
    private static string Key(byte[] xml) => Prefix + Convert.ToHexStringLower(SHA256.HashData(xml)) + ".xml";

    public IReadOnlyCollection<XElement> GetAllElements() => ReadAsync().GetAwaiter().GetResult();

    private async Task<List<XElement>> ReadAsync()
    {
        var elements = new List<XElement>();
        string? token = null;
        do
        {
            var page = await s3.ListObjectsV2Async(new ListObjectsV2Request
            {
                BucketName = Bucket, Prefix = Prefix, ContinuationToken = token,
            });
            foreach (var item in page.S3Objects ?? [])
            {
                using var response = await s3.GetObjectAsync(Bucket, item.Key);
                using var buffer = new MemoryStream();
                await response.ResponseStream.CopyToAsync(buffer);
                if (Key(buffer.ToArray()) != item.Key) throw new InvalidDataException("Повреждена запись ключей сессий");
                buffer.Position = 0;
                elements.Add(XElement.Load(buffer));
            }
            token = page.IsTruncated == true ? page.NextContinuationToken : null;
        } while (token is not null);
        return elements;
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        var bytes = Encoding.UTF8.GetBytes(element.ToString(SaveOptions.DisableFormatting));
        using var stream = new MemoryStream(bytes, writable: false);
        s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = Bucket, Key = Key(bytes), ContentType = "application/xml",
            InputStream = stream, UseChunkEncoding = false,
        }).GetAwaiter().GetResult();
    }
}
