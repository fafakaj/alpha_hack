namespace AlfaVovremya.Domain.Applications;

/// <summary>
/// Журнал заявки для клиента. Заметка движка решений («Балл 624, PD 3,2%, грейд B») — внутренняя оценка банка:
/// клиент видит вместо неё человеческий текст. Бэк-офис получает журнал как есть.
/// </summary>
public static class ClientHistory
{
    public const string AutomaticDecisionNote = "Банк оценил надёжность бизнеса и запас на платежи";
    public const string ManualReviewNote = "Заявку передали кредитному аналитику";

    public static IReadOnlyList<ApplicationEvent> Of(LoanApplication application) =>
        application.History.Where(e => e.Contact is null && e.ContactClosed != true).OrderBy(h => h.At).Select(ForClient).ToList();

    public static ApplicationEvent ForClient(ApplicationEvent e) =>
        // Идентификаторы (логин сотрудника, ID агента) — внутренние: клиенту хватает имени и роли
        e with
        {
            ActorId = null,
            Note = e.Actor == LoanApplication.EngineActor
                ? (e.To == ApplicationStatus.ManualReview ? ManualReviewNote : AutomaticDecisionNote)
                : e.Role == ActorRole.Agent && e.To == ApplicationStatus.AwaitingClient
                    ? "Агент отправил заявку на подтверждение"
                    : e.Note,
        };
}
