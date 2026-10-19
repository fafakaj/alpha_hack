using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Pipeline;

/// <summary>
/// Worker конвейера: забирает сообщения outbox через FOR UPDATE SKIP LOCKED (несколько экземпляров
/// не возьмут одно сообщение), выполняет шаг, при недоступности источника — повтор с экспоненциальной паузой.
/// </summary>
public sealed class OutboxWorker(
    IServiceScopeFactory scopes,
    IOptions<PipelineOptions> options,
    TimeProvider clock,
    ILogger<OutboxWorker> logger) : BackgroundService
{
    private const int BatchSize = 20;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Конвейер заявок запущен");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var processed = await ProcessBatchAsync(stoppingToken);
                if (processed == 0)
                    await Task.Delay(options.Value.PollIntervalMs, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Ошибка цикла конвейера");
                await Task.Delay(2000, stoppingToken);
            }
        }
    }

    private async Task<int> ProcessBatchAsync(CancellationToken ct)
    {
        var processed = 0;
        while (processed < BatchSize && await ProcessNextAsync(ct))
            processed++;
        return processed;
    }

    /// <summary>Одно сообщение — одна транзакция: ошибка шага не ломает остальные сообщения.</summary>
    private async Task<bool> ProcessNextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var processor = scope.ServiceProvider.GetRequiredService<PipelineProcessor>();
        var now = clock.GetUtcNow();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var message = await db.Outbox
            .FromSql($"""
                SELECT * FROM outbox_messages
                WHERE "ProcessedAt" IS NULL AND "AvailableAt" <= {now}
                ORDER BY "Id"
                LIMIT 1
                FOR UPDATE SKIP LOCKED
                """)
            .FirstOrDefaultAsync(ct);
        if (message is null) return false;

        message.Attempts++;
        try
        {
            var result = await processor.AdvanceAsync(message.ApplicationId, ct);
            message.ProcessedAt = clock.GetUtcNow();
            if (result == StepResult.RetryLater)
            {
                db.Outbox.Add(new OutboxMessage
                {
                    ApplicationId = message.ApplicationId,
                    CreatedAt = now,
                    AvailableAt = now + Backoff(message.Attempts),
                    Attempts = message.Attempts,
                });
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Шаг конвейера для заявки {ApplicationId} упал (попытка {Attempt})", message.ApplicationId, message.Attempts);
            await tx.RollbackAsync(ct);
            await MarkFailedAsync(message.Id, message.Attempts, ex.Message, ct);
        }
        return true;
    }

    private async Task MarkFailedAsync(long messageId, int attempts, string error, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var message = await db.Outbox.FirstAsync(m => m.Id == messageId, ct);
        var now = clock.GetUtcNow();
        message.Attempts = attempts;
        message.LastError = error.Length > 500 ? error[..500] : error;
        if (attempts >= options.Value.MaxAttempts)
            message.ProcessedAt = now; // dead letter: остаётся в таблице с ошибкой, разбирается вручную
        else
            message.AvailableAt = now + Backoff(attempts);
        await db.SaveChangesAsync(ct);
    }

    private static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, attempt)));
}
