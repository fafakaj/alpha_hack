using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Pipeline;

/// <summary>
/// Удаляет обработанные сообщения outbox старше <c>Pipeline:OutboxRetentionDays</c> — иначе таблица растёт с каждой заявкой.
/// Dead letter (обработано с ошибкой) остаётся: по нему разбирают сбой.
/// </summary>
public sealed class OutboxCleaner(IServiceScopeFactory scopes, IOptions<PipelineOptions> options, ILogger<OutboxCleaner> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var deleted = await CleanupAsync(stoppingToken);
                if (deleted > 0) logger.LogInformation("Outbox: удалено {Count} обработанных сообщений старше {Days} дн.", deleted, options.Value.OutboxRetentionDays);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Очистка outbox не удалась — повторим в следующий раз");
            }
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(Math.Max(1, options.Value.OutboxCleanupIntervalMinutes)), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    internal async Task<int> CleanupAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var days = Math.Max(1, options.Value.OutboxRetentionDays);
        return await db.Database.ExecuteSqlAsync($"""
            DELETE FROM outbox_messages
            WHERE "ProcessedAt" < now() - make_interval(days => {days}) AND "LastError" IS NULL
            """, ct);
    }
}
