using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Pipeline;

/// <summary>
/// Worker конвейера на аренде сообщений:
/// 1) короткая транзакция берёт пачку сообщений в аренду (<c>FOR UPDATE SKIP LOCKED</c>, <c>LockedUntil = now + lease</c>);
/// 2) шаги выполняются параллельно (не больше <c>Pipeline:Concurrency</c>), внешние вызовы — без открытой транзакции;
/// 3) результат шага сохраняется короткой транзакцией с проверкой версии заявки (xmin), отметка сообщения — только владельцем аренды.
/// Если экземпляр упал посреди шага, после истечения аренды сообщение подхватит другой экземпляр.
/// Аренда, паузы и отметки — по часам БД (<c>now()</c>): часы экземпляров могут расходиться, а база одна.
/// </summary>
public sealed class OutboxWorker(
    IServiceScopeFactory scopes,
    IOptions<PipelineOptions> options,
    ILogger<OutboxWorker> logger) : BackgroundService
{
    /// <summary>Кто держит аренду: имя хоста, процесс и случайный суффикс (несколько worker-ов в одном процессе различаются).</summary>
    public string InstanceId { get; } = $"{Environment.MachineName}/{Environment.ProcessId}/{Guid.NewGuid().ToString("N")[..8]}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Конвейер заявок запущен: {Instance}, пачка {BatchSize}, параллельно {Concurrency}",
            InstanceId, options.Value.BatchSize, options.Value.Concurrency);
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

    /// <summary>Берёт пачку в аренду и обрабатывает её. Возвращает число взятых сообщений.</summary>
    internal async Task<int> ProcessBatchAsync(CancellationToken ct)
    {
        var batch = await LeaseAsync(ct);
        if (batch.Count == 0) return 0;
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Value.Concurrency), CancellationToken = ct };
        await Parallel.ForEachAsync(batch, parallel, async (message, token) =>
        {
            try
            {
                await ProcessAsync(message, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
            {
                // Отметка сообщения не удалась (база моргнула): остальная пачка идёт дальше,
                // а это сообщение подхватят после истечения аренды
                logger.LogError(ex, "Не удалось отметить сообщение {MessageId} заявки {ApplicationId} — повторим после аренды", message.Id, message.ApplicationId);
            }
        });
        return batch.Count;
    }

    /// <summary>
    /// Одна команда = одна короткая транзакция: выбрать доступные сообщения (не обработаны, срок пришёл,
    /// аренды нет или она истекла), пропуская строки, которые прямо сейчас берёт другой экземпляр, и записать аренду.
    /// Попытка засчитывается при взятии: сообщение, которое роняет процесс, тоже дойдёт до dead letter.
    /// </summary>
    internal async Task<IReadOnlyList<OutboxMessage>> LeaseAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var lease = (double)options.Value.LeaseSeconds;
        var limit = Math.Max(1, options.Value.BatchSize);

        var leased = await db.Outbox
            .FromSql($"""
                UPDATE outbox_messages
                SET "LockedUntil" = now() + make_interval(secs => {lease}), "LockedBy" = {InstanceId}, "Attempts" = "Attempts" + 1
                WHERE "Id" IN (
                    SELECT "Id" FROM outbox_messages
                    WHERE "ProcessedAt" IS NULL AND "AvailableAt" <= now()
                      AND ("LockedUntil" IS NULL OR "LockedUntil" <= now())
                    ORDER BY "Id"
                    LIMIT {limit}
                    FOR UPDATE SKIP LOCKED)
                RETURNING *
                """)
            .AsNoTracking()
            .ToListAsync(ct);
        return leased.OrderBy(m => m.Id).ToList();
    }

    /// <summary>Один шаг одной заявки. Ошибка шага не ломает остальные сообщения пачки.</summary>
    internal async Task ProcessAsync(OutboxMessage message, CancellationToken ct)
    {
        StepResult result;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var processor = scope.ServiceProvider.GetRequiredService<PipelineProcessor>();
            result = await processor.AdvanceAsync(message.ApplicationId, ct, ParseStep(message.Step));
        }
        catch (DbUpdateConcurrencyException)
        {
            // Заявку в это же время изменил клиент или аналитик: шаг повторим на свежем состоянии сразу.
            // Это не сбой шага — попытку не тратим, иначе частые правки заявки довели бы её до dead letter
            logger.LogInformation("Заявка {ApplicationId} изменилась во время шага — повторим", message.ApplicationId);
            await RetryWithoutAttemptAsync(message, ct);
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Шаг конвейера для заявки {ApplicationId} упал (попытка {Attempt})", message.ApplicationId, message.Attempts);
            await FailAsync(message, ex.Message, sourceUnavailable: false, ct);
            return;
        }

        if (result == StepResult.RetryLater)
            await FailAsync(message, "Внешний источник недоступен", sourceUnavailable: true, ct);
        else
            await CompleteAsync(message, ct);
    }

    /// <summary>Шаг выполнен. Ошибка прошлых попыток стирается: обработанное с ошибкой — это только dead letter.</summary>
    private async Task CompleteAsync(OutboxMessage message, CancellationToken ct) =>
        await UpdateOwnedAsync(message, now => s => s
            .SetProperty(m => m.ProcessedAt, now)
            .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(m => m.LastError, (string?)null), ct);

    private async Task RetryWithoutAttemptAsync(OutboxMessage message, CancellationToken ct) =>
        await UpdateOwnedAsync(message, now => s => s
            .SetProperty(m => m.AvailableAt, now)
            .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(m => m.Attempts, m => m.Attempts - 1)
            .SetProperty(m => m.LastError, "Заявку одновременно изменили"), ct);

    /// <summary>
    /// Шаг не удался (источник недоступен или ошибка): то же сообщение откладывается с экспоненциальной паузой.
    /// После <c>Pipeline:MaxAttempts</c> попыток повторы не бесконечны — сообщение уходит в dead letter.
    /// </summary>
    private async Task FailAsync(OutboxMessage message, string error, bool sourceUnavailable, CancellationToken ct)
    {
        var lastError = error.Length > 500 ? error[..500] : error;
        if (message.Attempts >= options.Value.MaxAttempts)
        {
            await DeadLetterAsync(message, lastError, sourceUnavailable, ct);
            return;
        }
        var backoff = Backoff(message.Attempts);
        await UpdateOwnedAsync(message, now => s => s
            .SetProperty(m => m.AvailableAt, now + backoff)
            .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(m => m.LastError, lastError), ct);
    }

    /// <summary>
    /// Dead letter: сообщение остаётся в таблице с ошибкой, а заявка в той же транзакции помечается задержанной —
    /// клиент видит причину, аналитик — заявку в списке «требуют внимания» и кнопку «Повторить».
    /// </summary>
    private async Task DeadLetterAsync(OutboxMessage message, string lastError, bool sourceUnavailable, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var processor = scope.ServiceProvider.GetRequiredService<PipelineProcessor>();
        var now = await DbNowAsync(db, ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var updated = await Owned(db, message).ExecuteUpdateAsync(s => s
            .SetProperty(m => m.ProcessedAt, now)
            .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(m => m.LastError, lastError), ct);
        if (updated == 0)
        {
            logger.LogWarning("Аренда сообщения {MessageId} истекла до отметки — его уже взял другой экземпляр", message.Id);
            return;
        }
        await processor.MarkStalledAsync(message.ApplicationId, sourceUnavailable, ct);
        await tx.CommitAsync(ct);
        logger.LogError("Заявка {ApplicationId}: повторы исчерпаны ({Attempts}), сообщение {MessageId} в dead letter: {Error}",
            message.ApplicationId, message.Attempts, message.Id, lastError);
    }

    /// <summary>
    /// Отметку делает только владелец аренды: тот же экземпляр и та же попытка. Если аренда истекла и сообщение
    /// уже взял другой экземпляр, отметка не пишется — шаг идемпотентен, второй экземпляр его пропустит.
    /// </summary>
    private async Task UpdateOwnedAsync(
        OutboxMessage message,
        Func<DateTimeOffset, Action<Microsoft.EntityFrameworkCore.Query.UpdateSettersBuilder<OutboxMessage>>> setters,
        CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var updated = await Owned(db, message).ExecuteUpdateAsync(setters(await DbNowAsync(db, ct)), ct);
        if (updated == 0)
            logger.LogWarning("Аренда сообщения {MessageId} истекла до отметки — его уже взял другой экземпляр", message.Id);
    }

    /// <summary>Часы базы: по ним аренда и паузы одинаковы для всех экземпляров.</summary>
    internal static async Task<DateTimeOffset> DbNowAsync(AppDbContext db, CancellationToken ct) =>
        await db.Database.SqlQuery<DateTimeOffset>($"SELECT now() AS \"Value\"").SingleAsync(ct);

    private IQueryable<OutboxMessage> Owned(AppDbContext db, OutboxMessage message) =>
        db.Outbox.Where(m => m.Id == message.Id && m.LockedBy == InstanceId && m.Attempts == message.Attempts);

    private static ApplicationStatus? ParseStep(string? step) =>
        Enum.TryParse<ApplicationStatus>(step, out var status) ? status : null;

    private static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, attempt)));
}
