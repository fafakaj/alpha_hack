using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Domain.Applications;

public enum ApplicationStatus
{
    /// <summary>Черновик агента: клиент и банк его ещё не получили.</summary>
    Draft,

    /// <summary>Агент отправил заявку клиенту: в банк она уйдёт только после подтверждения и согласий клиента.</summary>
    AwaitingClient,
    Submitted,
    Validation,
    NeedInfo,
    Enrichment,
    Scoring,
    ManualReview,
    Approved,
    CounterOffer,
    Rejected,
    OfferAccepted,
    Signing,
    Disbursed,
    Cancelled,
}

/// <summary>Таблица допустимых переходов — та же, что на диаграмме состояний (docs/architecture.md §2.4).</summary>
public static class StatusTransitions
{
    private static readonly Dictionary<ApplicationStatus, ApplicationStatus[]> Allowed = new()
    {
        [ApplicationStatus.Draft] = [ApplicationStatus.Submitted, ApplicationStatus.AwaitingClient, ApplicationStatus.Cancelled],
        [ApplicationStatus.AwaitingClient] = [ApplicationStatus.Draft, ApplicationStatus.Submitted, ApplicationStatus.Cancelled],
        [ApplicationStatus.Submitted] = [ApplicationStatus.Validation, ApplicationStatus.Cancelled],
        [ApplicationStatus.Validation] = [ApplicationStatus.NeedInfo, ApplicationStatus.Enrichment, ApplicationStatus.Cancelled],
        [ApplicationStatus.NeedInfo] = [ApplicationStatus.Validation, ApplicationStatus.ManualReview, ApplicationStatus.Cancelled],
        [ApplicationStatus.Enrichment] = [ApplicationStatus.Scoring, ApplicationStatus.Cancelled],
        [ApplicationStatus.Scoring] = [ApplicationStatus.Approved, ApplicationStatus.CounterOffer, ApplicationStatus.ManualReview, ApplicationStatus.Rejected],
        // Клиент может отозвать заявку, пока её смотрит аналитик: передумал или нашёл деньги — ждать решения незачем
        [ApplicationStatus.ManualReview] = [ApplicationStatus.Approved, ApplicationStatus.CounterOffer, ApplicationStatus.NeedInfo, ApplicationStatus.Rejected, ApplicationStatus.Cancelled],
        [ApplicationStatus.Approved] = [ApplicationStatus.OfferAccepted, ApplicationStatus.Cancelled],
        [ApplicationStatus.CounterOffer] = [ApplicationStatus.OfferAccepted, ApplicationStatus.Cancelled],
        [ApplicationStatus.OfferAccepted] = [ApplicationStatus.Signing, ApplicationStatus.Cancelled],
        [ApplicationStatus.Signing] = [ApplicationStatus.Disbursed],
        [ApplicationStatus.Rejected] = [],
        [ApplicationStatus.Disbursed] = [],
        [ApplicationStatus.Cancelled] = [],
    };

    /// <summary>Заявка агента до подтверждения клиентом: в банк не ушла, на лимиты и очередь не влияет.</summary>
    public static IReadOnlySet<ApplicationStatus> NotSent { get; } = new HashSet<ApplicationStatus>
    {
        ApplicationStatus.Draft,
        ApplicationStatus.AwaitingClient,
    };

    /// <summary>Статусы, в которых заявку двигает конвейер (worker), а не человек.</summary>
    public static IReadOnlySet<ApplicationStatus> Automatic { get; } = new HashSet<ApplicationStatus>
    {
        ApplicationStatus.Submitted,
        ApplicationStatus.Validation,
        ApplicationStatus.Enrichment,
        ApplicationStatus.Scoring,
        ApplicationStatus.Signing,
    };

    public static bool CanMove(ApplicationStatus from, ApplicationStatus to) => Allowed[from].Contains(to);

    public static void EnsureAllowed(ApplicationStatus from, ApplicationStatus to)
    {
        if (!CanMove(from, to))
            throw new DomainException($"Недопустимый переход статуса {from} → {to}");
    }
}
