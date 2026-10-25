using AlfaVovremya.Application;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Pipeline;

/// <summary>
/// Worker конвейера на аренде сообщений (lease): короткой транзакцией забирает сообщение outbox
/// (FOR UPDATE SKIP LOCKED + «занято до»), выполняет шаг уже вне транзакции — внешние HTTP-вызовы не держат
/// блокировок в БД, — и отмечает результат. Если экземпляр упал, аренда истекает и сообщение берёт другой.
/// Несколько циклов обработки работают параллельно; двойную обработку одной заявки исключает оптимистичная
/// блокировка агрегата (xmin). Источник недоступен — повтор с паузой; шаг упал MaxAttempts раз — dead letter,
/// а заявка помечается для дежурного аналитика.
/// </summary>
public sealed class OutboxWorker(
    IServiceScopeFactory scopes,
    IOptions<PipelineOptions> options,
    TimeProvider clock,
    ILogger<OutboxWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Конвейер заявок запущен: {Parallelism} обработчика", options.Value.Parallelism);
        var loops = Enumerable.Range(0, Math.Max(1, options.Value.Parallelism)).Select(_ => LoopAsync(stoppingToken));
        await Task.WhenAll(loops);
    }

    private async Task LoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await ProcessNextAsync(stoppingToken))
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

    /// <summary>Аренда: одно сообщение, транзакция на время UPDATE … RETURNING.</summary>
    private async Task<OutboxMessage?> ClaimAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();
        var until = now + Lease;
        var claimed = await db.Outbox
            .FromSql($"""
                UPDATE outbox_messages SET "LockedUntil" = {until}, "Attempts" = "Attempts" + 1
                WHERE "Id" = (
                    SELECT "Id" FROM outbox_messages
                    WHERE "ProcessedAt" IS NULL AND "AvailableAt" <= {now} AND ("LockedUntil" IS NULL OR "LockedUntil" < {now})
                    ORDER BY "Id"
                    LIMIT 1
                    FOR UPDATE SKIP LOCKED)
                RETURNING *
                """)
            .AsNoTracking()
            .ToListAsync(ct);
        return claimed.FirstOrDefault();
    }

    private async Task<bool> ProcessNextAsync(CancellationToken ct)
    {
        var message = await ClaimAsync(ct);
        if (message is null) return false;

        StepResult result;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            result = await scope.ServiceProvider.GetRequiredService<PipelineProcessor>().AdvanceAsync(message.ApplicationId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Шаг конвейера для заявки {ApplicationId} упал (сбой {Failure})", message.ApplicationId, message.Failures + 1);
            await FailAsync(message, ex.Message, ct);
            return true;
        }

        var now = clock.GetUtcNow();
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (result == StepResult.RetryLater)
                await db.Outbox.Where(m => m.Id == message.Id).ExecuteUpdateAsync(u => u
                    .SetProperty(m => m.AvailableAt, now + Backoff(message.Attempts))
                    .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null), ct);
            else
                await db.Outbox.Where(m => m.Id == message.Id).ExecuteUpdateAsync(u => u
                    .SetProperty(m => m.ProcessedAt, now)
                    .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null), ct);
        }
        return true;
    }

    private async Task FailAsync(OutboxMessage message, string error, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();
        var failures = message.Failures + 1;
        var deadLetter = failures >= options.Value.MaxAttempts;
        var text = error.Length > 500 ? error[..500] : error;
        await db.Outbox.Where(m => m.Id == message.Id).ExecuteUpdateAsync(u => u
            .SetProperty(m => m.Failures, failures)
            .SetProperty(m => m.LastError, text)
            .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(m => m.AvailableAt, now + Backoff(failures))
            .SetProperty(m => m.ProcessedAt, deadLetter ? now : (DateTimeOffset?)null), ct);
        if (!deadLetter) return;

        // Dead letter: сообщение остаётся в таблице с ошибкой, а заявка — в очереди «Требуют внимания» бэк-офиса
        logger.LogError("Заявка {ApplicationId}: шаг конвейера в dead letter после {Failures} сбоев", message.ApplicationId, failures);
        try
        {
            var repository = scope.ServiceProvider.GetRequiredService<ILoanApplicationRepository>();
            if (await repository.FindAsync(message.ApplicationId, ct) is { } application)
            {
                application.MarkPipelineFailure($"Шаг конвейера не выполнился: {text}", now);
                await repository.SaveChangesAsync(ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Не удалось пометить заявку {ApplicationId} для аналитика", message.ApplicationId);
        }
    }

    private static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, Math.Min(attempt, 10))));
}
