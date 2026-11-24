using AlfaVovremya.Domain.Applications;

namespace AlfaVovremya.Application.Pipeline;

/// <summary>Вид фоновой работы. Очередь, аренда, повторы и dead letter у всех общие, обработчик и параллельность — свои.</summary>
public enum OutboxKind
{
    /// <summary>Шаг конвейера заявки.</summary>
    Pipeline,

    /// <summary>Проверка черновика агента (J17).</summary>
    DraftCheck,

    /// <summary>Обработка дня кредита (J3).</summary>
    LoanDay,

    /// <summary>Расчёт предложений банка (J1).</summary>
    OfferScan,

    /// <summary>Уборка файлов без записи (J10).</summary>
    DocumentSweep,
}

/// <summary>О чём сообщение: ID заявки, кредита или компании — определяет вид; Step — уточнение для обработчика.</summary>
public sealed record OutboxWork(Guid SubjectId, string? Step);

/// <summary>
/// Обработчик одного вида сообщений. Обязан быть идемпотентным: после истечения аренды сообщение придёт снова.
/// Вид без обработчика worker не берёт — сообщения ждут в очереди и видны в метриках.
/// </summary>
public interface IOutboxHandler
{
    OutboxKind Kind { get; }

    Task<StepResult> HandleAsync(OutboxWork work, CancellationToken ct);

    /// <summary>Повторы исчерпаны. Вызывается в той же транзакции, что и перенос сообщения в dead letter.</summary>
    Task DeadLetteredAsync(OutboxWork work, bool sourceUnavailable, CancellationToken ct);
}

/// <summary>Конвейер заявок: шаг — статус, для которого записано сообщение.</summary>
public sealed class PipelineHandler(PipelineProcessor processor) : IOutboxHandler
{
    public OutboxKind Kind => OutboxKind.Pipeline;

    public Task<StepResult> HandleAsync(OutboxWork work, CancellationToken ct) =>
        processor.AdvanceAsync(work.SubjectId, ct, Enum.TryParse<ApplicationStatus>(work.Step, out var status) ? status : null);

    public Task DeadLetteredAsync(OutboxWork work, bool sourceUnavailable, CancellationToken ct) =>
        processor.MarkStalledAsync(work.SubjectId, sourceUnavailable, ct);
}
