namespace AlfaVovremya.Domain.Applications;

public enum ApplicationAction
{
    ConfirmDraft,
    AcceptOffer,
    Sign,
    UploadDocument,
    Cancel,
    EditDraft,
    SendDraft,
    Decide,
    RetryPipeline,
}

/// <summary>Действие по заявке с причиной (F3): чужое роли в список не попадает, недоступное сейчас — попадает с причиной.</summary>
public sealed record AvailableApplicationAction(ApplicationAction Code, bool Allowed, string? ReasonCode = null, string? Reason = null);

public static class ApplicationActionCatalog
{
    private static readonly IReadOnlyDictionary<ActorRole, ApplicationAction[]> ByRole = new Dictionary<ActorRole, ApplicationAction[]>
    {
        [ActorRole.Client] = [ApplicationAction.ConfirmDraft, ApplicationAction.AcceptOffer, ApplicationAction.Sign, ApplicationAction.UploadDocument, ApplicationAction.Cancel],
        [ActorRole.Agent] = [ApplicationAction.EditDraft, ApplicationAction.SendDraft, ApplicationAction.UploadDocument],
        [ActorRole.Underwriter] = [ApplicationAction.Decide, ApplicationAction.RetryPipeline],
    };

    public static IReadOnlyList<ApplicationAction> Of(ActorRole role) => ByRole.TryGetValue(role, out var actions) ? actions : [];

    public static IReadOnlyList<AvailableApplicationAction> For(LoanApplication a, ActorRole role, DateTimeOffset now) =>
        [.. Of(role).Where(code => code != ApplicationAction.ConfirmDraft || a.Channel == ApplicationChannel.Agent).Select(code => Problem(a, code, role, now) is { } reason
            ? new AvailableApplicationAction(code, false, "NOT_NOW", reason)
            : new AvailableApplicationAction(code, true))];

    private static string? Problem(LoanApplication a, ApplicationAction code, ActorRole role, DateTimeOffset now) => code switch
    {
        ApplicationAction.ConfirmDraft => a.Status == ApplicationStatus.AwaitingClient ? null : "Заявка не ждёт вашего подтверждения",
        ApplicationAction.AcceptOffer => a.OfferExpired(now) ? "Срок предложения истёк" : a.Status is ApplicationStatus.Approved or ApplicationStatus.CounterOffer ? null : "Предложения банка пока нет",
        ApplicationAction.Sign => a.OfferExpired(now) ? "Срок предложения истёк" : a.Status == ApplicationStatus.OfferAccepted ? null : "Сначала примите условия",
        ApplicationAction.UploadDocument => role == ActorRole.Agent
            ? a.Status is ApplicationStatus.NeedInfo or ApplicationStatus.Draft ? null : "Банк сейчас не запрашивает документы"
            : a.Status is ApplicationStatus.NeedInfo or ApplicationStatus.ManualReview or ApplicationStatus.Submitted or ApplicationStatus.Validation ? null : "Документы можно загрузить, пока заявка на рассмотрении",
        ApplicationAction.Cancel => StatusTransitions.CanMove(a.Status, ApplicationStatus.Cancelled) ? null : "На этом этапе отменить нельзя",
        ApplicationAction.EditDraft => StatusTransitions.NotSent.Contains(a.Status) ? null : "Клиент уже подтвердил заявку",
        ApplicationAction.SendDraft => a.Status == ApplicationStatus.Draft ? null : "Отправить можно только черновик",
        ApplicationAction.Decide => a.Status == ApplicationStatus.ManualReview ? null : "Заявка не ждёт решения аналитика",
        ApplicationAction.RetryPipeline => a.IsStalled ? null : "Конвейер работает сам",
        _ => "Недоступно",
    };
}
