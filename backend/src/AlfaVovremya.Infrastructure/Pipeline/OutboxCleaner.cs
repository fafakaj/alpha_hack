using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Pipeline;

/// <summary>
/// Очистка outbox: успешно обработанные сообщения старше <c>Pipeline:OutboxRetentionDays</c> удаляются
/// раз в <c>Pipeline:OutboxCleanupIntervalMinutes</c>, чтобы таблица и индекс аренды не росли бесконечно.
/// Причина задержки заявки остаётся в самой заявке и её журнале. Возраст считается по часам PostgreSQL.
/// </summary>
public sealed class OutboxCleaner(
    IServiceScopeFactory scopes,
    IOptions<PipelineOptions> options,
    ILogger<OutboxCleaner> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, options.Value.OutboxCleanupIntervalMinutes)));
        do
        {
            try
            {
                var deleted = await CleanupAsync(stoppingToken);
                if (deleted > 0)
                    logger.LogInformation("Очистка outbox: удалено {Count} обработанных сообщений", deleted);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Очистка не срочная: сбой не мешает конвейеру, повторим в следующий раз
                logger.LogWarning(ex, "Очистка outbox не удалась");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Удаляет старые обработанные сообщения. Возвращает их число.</summary>
    internal async Task<int> CleanupAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (db.Database.IsSqlite())
            await db.Database.ExecuteSqlAsync($"DELETE FROM login_windows WHERE expires_at <= {DateTimeOffset.UtcNow.UtcTicks}", ct);
        else
            await db.Database.ExecuteSqlRawAsync("DELETE FROM login_windows WHERE expires_at <= now()", ct);
        var retention = TimeSpan.FromDays(Math.Max(1, options.Value.OutboxRetentionDays));
        var cutoff = await db.StorageTimeAsync(ct) - retention;
        return await db.Outbox
            // Dead letter (обработано, но с причиной LastError) — след ошибки для разбора, не удаляется
            .Where(m => m.ProcessedAt != null && m.LastError == null && m.ProcessedAt < cutoff)
            .ExecuteDeleteAsync(ct);
    }
}
