using AlfaVovremya.Infrastructure.Documents;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Observability;

public sealed record BucketUsage(long Bytes, long Objects, DateTimeOffset MeasuredAt);

/// <summary>Обходит закрытый бакет в фоне. Запрос /metrics читает последний завершённый замер.</summary>
public sealed class BucketUsageSampler(IAmazonS3 s3, IOptions<DocumentStoreOptions> options, TimeProvider clock,
    ILogger<BucketUsageSampler> logger) : BackgroundService
{
    private volatile BucketUsage? _latest;
    public BucketUsage? Latest => _latest;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15), clock);
        do
        {
            try
            {
                await MeasureAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Не удалось измерить объём бакета");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task MeasureAsync(CancellationToken ct)
    {
        long bytes = 0, objects = 0;
        string? token = null;
        do
        {
            var page = await s3.ListObjectsV2Async(new ListObjectsV2Request
            {
                BucketName = options.Value.Bucket,
                ContinuationToken = token,
            }, ct);
            foreach (var item in page.S3Objects ?? [])
            {
                bytes += item.Size ?? throw new InvalidDataException("S3 вернул объект без размера");
                objects++;
            }
            token = page.IsTruncated == true ? page.NextContinuationToken : null;
        } while (token != null);
        _latest = new BucketUsage(bytes, objects, clock.GetUtcNow());
    }
}
