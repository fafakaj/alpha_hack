using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Infrastructure.Observability;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Pipeline;

/// <summary>
/// Worker фоновой работы на аренде сообщений; что делать с сообщением, решает <see cref="IOutboxHandler"/> его вида:
/// 1) короткая транзакция берёт пачку сообщений в аренду (<c>FOR UPDATE SKIP LOCKED</c>, <c>LockedUntil = now() + lease</c>);
/// 2) шаги выполняются параллельно (не больше <c>Pipeline:Concurrency</c>), внешние вызовы — без открытой транзакции;
/// 3) результат шага сохраняется короткой транзакцией с проверкой версии объекта (xmin), отметка сообщения — только владельцем аренды.
/// Если экземпляр упал посреди шага, после истечения аренды сообщение подхватит другой экземпляр.
/// Время аренды, паузы и отметок — по часам PostgreSQL (<c>now()</c>), а не экземпляра: при расхождении часов
/// между экземплярами один не заберёт чужую действующую аренду и не пропустит доступное сообщение.
/// </summary>
public sealed class OutboxWorker(
    IServiceScopeFactory scopes,
    IOptions<PipelineOptions> options,
    ILogger<OutboxWorker> logger,
    S3StateCache? objectState = null) : BackgroundService
{
    /// <summary>Кто держит аренду: имя хоста, процесс и случайный суффикс (несколько worker-ов в одном процессе различаются).</summary>
    public string InstanceId { get; } = $"{Environment.MachineName}/{Environment.ProcessId}/{Guid.NewGuid().ToString("N")[..8]}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        OutboxKind[] kinds;
        await using (var scope = scopes.CreateAsyncScope())
            kinds = [.. scope.ServiceProvider.GetServices<IOutboxHandler>().Select(h => h.Kind)];
        logger.LogInformation("Фоновая обработка запущена: {Instance}, виды {Kinds}, пачка {BatchSize}", InstanceId, string.Join(", ", kinds), options.Value.BatchSize);
        // S3 commits share one ETag. A single worker rotates through all queues without racing itself.
        if (objectState is not null) await RunAsync(kinds, stoppingToken);
        else await Task.WhenAll(kinds.Select(kind => RunAsync([kind], stoppingToken)));
    }

    private async Task RunAsync(OutboxKind[] kinds, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var processed = 0;
            foreach (var kind in kinds)
            {
                try { processed += await ProcessBatchAsync(stoppingToken, kind); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception ex) { logger.LogError(ex, "Ошибка цикла {Kind}", kind); }
            }
            if (processed == 0) await Task.Delay(options.Value.PollIntervalMs, stoppingToken);
        }
    }

    /// <summary>Берёт пачку в аренду и обрабатывает её. Возвращает число взятых сообщений.</summary>
    internal async Task<int> ProcessBatchAsync(CancellationToken ct, OutboxKind kind = OutboxKind.Pipeline, Guid[]? subjects = null,
        int? concurrency = null)
    {
        var batch = await LeaseAsync(ct, kind, subjects);
        if (batch.Count == 0) return 0;
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, concurrency ?? options.Value.KindConcurrency.GetValueOrDefault(kind, options.Value.Concurrency)), CancellationToken = ct };
        await Parallel.ForEachAsync(batch, parallel, async (message, token) =>
        {
            try
            {
                await ProcessAsync(message, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
            {
                // Не записалась отметка (сбой соединения с БД и т. п.): остальные сообщения пачки обрабатываются дальше,
                // это возьмут снова, когда истечёт аренда, — шаг идемпотентен
                logger.LogError(ex, "Не удалось отметить сообщение {MessageId} ({Kind} {SubjectId})", message.Id, message.Kind, message.SubjectId);
            }
        });
        return batch.Count;
    }

    /// <summary>
    /// Одна команда = одна короткая транзакция: выбрать доступные сообщения (не обработаны, срок пришёл,
    /// аренды нет или она истекла), пропуская строки, которые прямо сейчас берёт другой экземпляр, и записать аренду.
    /// Попытка засчитывается при взятии: сообщение, которое роняет процесс, тоже дойдёт до dead letter.
    /// </summary>
    internal async Task<IReadOnlyList<OutboxMessage>> LeaseAsync(CancellationToken ct, OutboxKind kind = OutboxKind.Pipeline, Guid[]? subjects = null)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var selected = subjects ?? Array.Empty<Guid>();
        var all = subjects is null;
        var lease = TimeSpan.FromSeconds(options.Value.LeaseSeconds);
        var limit = Math.Max(1, options.Value.BatchSize);
        var name = kind.ToString();

        if (db.Database.IsSqlite())
        {
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var available = db.Outbox.Where(m => m.Kind == kind && m.ProcessedAt == null && m.AvailableAt <= now &&
                (m.LockedUntil == null || m.LockedUntil <= now));
            if (!all) available = available.Where(m => selected.Contains(m.SubjectId));
            var batch = await available.OrderBy(m => m.Id).Take(all ? 1 : limit).ToListAsync(ct);
            foreach (var message in batch)
            {
                message.LockedUntil = now + lease;
                message.LockedBy = InstanceId;
                message.Attempts++;
            }
            if (batch.Count > 0) await db.SaveChangesAsync(ct);
            try { await tx.CommitAsync(ct); }
            catch (DbUpdateConcurrencyException) { return []; }
            return batch;
        }
        var leased = await db.Outbox
            .FromSql($"""
                UPDATE outbox_messages
                SET "LockedUntil" = now() + {lease}, "LockedBy" = {InstanceId}, "Attempts" = "Attempts" + 1
                WHERE "Id" IN (
                    SELECT "Id" FROM outbox_messages
                    WHERE "Kind" = {name} AND "ProcessedAt" IS NULL AND "AvailableAt" <= now()
                      AND ("LockedUntil" IS NULL OR "LockedUntil" <= now())
                      AND ({all} OR "SubjectId" = ANY({selected}))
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
        using var activity = Tracing.StartStep(message.Kind.ToString(), message.TraceParent);
        StepResult result;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            result = await Handler(scope.ServiceProvider, message).HandleAsync(Work(message), ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Объект в это же время изменил клиент или аналитик: шаг повторим на свежем состоянии
            logger.LogInformation("{Kind} {SubjectId}: объект изменился во время шага — повторим", message.Kind, message.SubjectId);
            await ReleaseAsync(message, ct);
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            activity?.SetStatus(System.Diagnostics.ActivityStatusCode.Error, ex.Message);
            logger.LogError(ex, "{Kind} {SubjectId}: шаг упал (попытка {Attempt})", message.Kind, message.SubjectId, message.Attempts);
            await FailAsync(message, ex.Message, sourceUnavailable: false, ct);
            return;
        }

        if (result == StepResult.RetryLater)
            await FailAsync(message, "Внешний источник недоступен", sourceUnavailable: true, ct);
        else
            await CompleteAsync(message, ct);
    }

    /// <summary>
    /// Шаг выполнен. Здесь и в остальных отметках <c>DateTimeOffset.UtcNow</c> внутри ExecuteUpdate не вычисляется
    /// в приложении: Npgsql переводит его в <c>now()</c> PostgreSQL. Ошибка прошлых попыток стирается:
    /// обработанное сообщение с LastError — это dead letter, и очистка его не удаляет.
    /// </summary>
    private Task CompleteAsync(OutboxMessage message, CancellationToken ct) =>
        UpdateOwnedAsync(message, (s, now) => s
            .SetProperty(m => m.ProcessedAt, now)
            .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(m => m.LastError, (string?)null), ct);

    /// <summary>
    /// Конфликт версии заявки (xmin) — не сбой шага: попытка не расходуется (её засчитали при взятии — возвращаем),
    /// аренда снимается, и сообщение сразу доступно снова. Иначе частые правки клиента довели бы заявку до dead letter.
    /// </summary>
    private Task ReleaseAsync(OutboxMessage message, CancellationToken ct) =>
        UpdateOwnedAsync(message, (s, _) => s
            .SetProperty(m => m.Attempts, m => m.Attempts - 1)
            .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null), ct);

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
        await UpdateOwnedAsync(message, (s, now) => s
            .SetProperty(m => m.AvailableAt, now + backoff)
            .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(m => m.LastError, lastError), ct);
    }

    /// <summary>
    /// Dead letter: сообщение остаётся в таблице с ошибкой, а обработчик в той же транзакции отмечает объект. Заявка становится задержанной —
    /// клиент видит причину, аналитик — заявку в списке «требуют внимания» и кнопку «Повторить».
    /// </summary>
    private async Task DeadLetterAsync(OutboxMessage message, string lastError, bool sourceUnavailable, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = await db.StorageTimeAsync(ct);
        var updated = await Owned(db, message).ExecuteUpdateAsync(s => s
            .SetProperty(m => m.ProcessedAt, now)
            .SetProperty(m => m.LockedUntil, (DateTimeOffset?)null)
            .SetProperty(m => m.LastError, lastError), ct);
        if (updated == 0)
        {
            logger.LogWarning("Аренда сообщения {MessageId} истекла до отметки — его уже взял другой экземпляр", message.Id);
            return;
        }
        await Handler(scope.ServiceProvider, message).DeadLetteredAsync(Work(message), sourceUnavailable, ct);
        await tx.CommitAsync(ct);
        logger.LogError("{Kind} {SubjectId}: повторы исчерпаны ({Attempts}), сообщение {MessageId} в dead letter: {Error}",
            message.Kind, message.SubjectId, message.Attempts, message.Id, lastError);
    }

    /// <summary>
    /// Отметку делает только владелец аренды: тот же экземпляр и та же попытка. Если аренда истекла и сообщение
    /// уже взял другой экземпляр, отметка не пишется — шаг идемпотентен, второй экземпляр его пропустит.
    /// </summary>
    private async Task UpdateOwnedAsync(
        OutboxMessage message,
        Action<Microsoft.EntityFrameworkCore.Query.UpdateSettersBuilder<OutboxMessage>, DateTimeOffset> setters,
        CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = await db.StorageTimeAsync(ct);
            try
            {
                var updated = await Owned(db, message).ExecuteUpdateAsync(s => setters(s, now), ct);
                if (updated == 0)
                    logger.LogWarning("Аренда сообщения {MessageId} истекла до отметки — его уже взял другой экземпляр", message.Id);
                return;
            }
            catch (DbUpdateConcurrencyException) when (db.Database.IsSqlite() && attempt < 3)
            {
                // Recheck the owner and attempt number against the new S3 revision.
                await Task.Delay(Random.Shared.Next(10, 50), ct);
            }
        }
    }

    private IQueryable<OutboxMessage> Owned(AppDbContext db, OutboxMessage message) =>
        db.Outbox.Where(m => m.Id == message.Id && m.LockedBy == InstanceId && m.Attempts == message.Attempts);

    private static IOutboxHandler Handler(IServiceProvider services, OutboxMessage message) =>
        services.GetServices<IOutboxHandler>().Single(h => h.Kind == message.Kind);

    private static OutboxWork Work(OutboxMessage message) => new(message.SubjectId, message.Step);

    private static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, attempt)));
}
