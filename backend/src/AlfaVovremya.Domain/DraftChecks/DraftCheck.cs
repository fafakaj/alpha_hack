namespace AlfaVovremya.Domain.DraftChecks;

public enum DraftGateCode
{
    ClientActive,
    MandateValid,
    TermsAllowed,
    NoDuplicate,
    DocsReady,
    TurnoverKnown,
    DataFresh,
    OfferMatch,
}

public enum DraftCheckStatus
{
    Queued,
    Running,
    Passed,
    Warning,
    Blocked,

    /// <summary>Источник не ответил или гейт не уложился в срок: повторим.</summary>
    Failed,
}

/// <summary>Результат гейта: что не так и что сделать.</summary>
public sealed record GateResult(DraftCheckStatus Status, string Message, string? Action = null)
{
    public static GateResult Ok(string message) => new(DraftCheckStatus.Passed, message);
    public static GateResult Warn(string message, string? action = null) => new(DraftCheckStatus.Warning, message, action);
    public static GateResult Block(string message, string? action = null) => new(DraftCheckStatus.Blocked, message, action);
}

/// <summary>Проверка одной редакции черновика одним гейтом. Правка черновика — новая редакция: старые строки остаются историей.</summary>
public sealed class DraftCheck
{
    private DraftCheck() => Message = string.Empty; // для EF Core

    public DraftCheck(Guid applicationId, int revision, DraftGateCode gate, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7(now);
        (ApplicationId, Revision, Gate, Status, StartedAt, Message) = (applicationId, revision, gate, DraftCheckStatus.Running, now, "Проверяем");
    }

    public Guid Id { get; private set; }
    public Guid ApplicationId { get; private set; }
    public int Revision { get; private set; }
    public DraftGateCode Gate { get; private set; }
    public DraftCheckStatus Status { get; private set; }
    public string Message { get; private set; }
    public string? Action { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public int Attempt { get; private set; }

    public void Start(DateTimeOffset now) => (Status, StartedAt, FinishedAt, Message, Action) = (DraftCheckStatus.Running, now, null, "Проверяем", null);

    public void Finish(GateResult result, DateTimeOffset now)
    {
        Attempt++;
        (Status, Message, Action, FinishedAt) = (result.Status, result.Message, result.Action, now);
    }
}
