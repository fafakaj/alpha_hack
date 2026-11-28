using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Offers;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Application.Notifications;

/// <summary>
/// Кого и о чём уведомить по событию. Чистые правила: вызываются при сохранении, в той же транзакции.
/// Того, кто сам совершил действие, не уведомляем. Внутренней оценки банка (балл, PD, грейд) в текстах нет.
/// </summary>
public static class NotificationRules
{
    public static IEnumerable<Notification> For(LoanApplication a, ApplicationStatusChanged e)
    {
        var what = $"{ProductCatalog.Get(a.Product).Name}, A-{a.Number}";
        var by = a.History.LastOrDefault(h => h.To == e.To && h.From == e.From)?.Role;
        Notification Client(string title, string text) => new(RecipientRole.Client, a.CompanyInn, title, text, e.OccurredAt, a.Id);
        Notification Bank(string title, string text) => new(RecipientRole.Bank, null, title, text, e.OccurredAt, a.Id);
        IEnumerable<Notification> Agent(string title, string text) =>
            a.AgentId is { } agent && by != ActorRole.Agent ? [new Notification(RecipientRole.Agent, agent, title, text, e.OccurredAt, a.Id)] : [];

        switch (e.To)
        {
            case ApplicationStatus.AwaitingClient:
                return [Client("Агент подготовил заявку", $"{what}: {a.AgentName} ({a.AgentOrganization}) просит проверить условия. В банк заявка уйдёт только после вашего подтверждения.")];
            case ApplicationStatus.Draft:
                return by == ActorRole.Client
                    ? Agent("Клиент вернул заявку", $"{what}: посмотрите комментарий клиента и исправьте условия.")
                    : [Client("Агент меняет заявку", $"{what}: агент забрал её, чтобы изменить условия. Подтверждать пока нечего.")];
            case ApplicationStatus.Submitted:
                return Agent("Клиент подтвердил заявку", $"{what}: заявка ушла в банк.");
            case ApplicationStatus.NeedInfo:
                var asked = a.InfoRequest is { ByAnalyst: true } info ? info.What : "нужна выписка по счёту за 6 месяцев";
                return [Client("Банк просит документы", $"{what}: {asked}"), .. Agent("Банк просит документы", $"{what}: {asked}")];
            case ApplicationStatus.ManualReview:
                return [Bank("Заявка ждёт аналитика", what), .. Agent("Заявку смотрит аналитик", what)];
            case ApplicationStatus.Approved:
                return [Client("Кредит одобрен", $"{what}: посмотрите условия и примите оферту."), .. Agent("Кредит одобрен", $"{what}: клиент решает, принять ли условия.")];
            case ApplicationStatus.CounterOffer:
                return [Client("Банк предлагает другие условия", $"{what}: посмотрите оферту."), .. Agent("Банк предложил другие условия", $"{what}: решение за клиентом.")];
            case ApplicationStatus.Rejected:
                return [Client("По заявке отказ", $"{what}: причины и план — в карточке заявки."), .. Agent("По заявке отказ", what)];
            case ApplicationStatus.Disbursed:
                return [Client("Деньги на счёте", what), .. Agent("Кредит выдан", $"{what}: вознаграждение начислено.")];
            case ApplicationStatus.Cancelled when e.From is not null:
                var ended = by == ActorRole.System
                    ? new[] { Client("Срок предложения истёк", $"{what}: подайте заявку заново — условия пересчитаем.") }
                    : [];
                // Черновик, который агент не отправлял, клиент не видел — об удалении его не уведомляем
                return [.. ended, .. Agent("Заявка отменена", $"{what}: {a.History[^1].Note ?? "клиент отменил заявку"}")];
            default:
                return [];
        }
    }

    /// <summary>Отправленное предложение: клиенту или агенту, которому его передали.</summary>
    public static IEnumerable<Notification> For(BankOffer offer)
    {
        var what = $"{ProductCatalog.Get(offer.Product).Name}, {offer.Amount:N0} ₽ под {offer.Rate * 100:0.##}%. {offer.Reasons.FirstOrDefault()}";
        yield return offer.AgentId is { } agent
            ? new Notification(RecipientRole.Agent, agent, "Предложите клиенту", $"Клиент с ИНН {offer.CompanyInn}: {what}", offer.SentAt!.Value)
            : new Notification(RecipientRole.Client, offer.CompanyInn, "Для вас одобрено предварительно", what, offer.SentAt!.Value);
    }

    /// <summary>Ранний сигнал по кредиту: клиенту — что будет и что сделать, банку — что случилось. Агенту — ничего: после выдачи он видит только «действует / закрыт».</summary>
    public static IEnumerable<Notification> For(Loan loan, LoanSignal signal) =>
    [
        new Notification(RecipientRole.Client, loan.CompanyInn, $"Кредит К-{loan.Number}: {(signal.Level == SignalLevel.Red ? "риск просрочки" : "обратите внимание")}", $"{signal.Message} {signal.Advice}", signal.RaisedAt, loanId: loan.Id),
        new Notification(RecipientRole.Bank, null, $"Сигнал по кредиту К-{loan.Number}", signal.Message, signal.RaisedAt, loanId: loan.Id),
    ];

    public static IEnumerable<Notification> For(AgentMandate m, MandateChanged e) => e.Status switch
    {
        MandateStatus.Active when e.Change == MandateChange.RenewalRequested =>
            [new Notification(RecipientRole.Client, m.CompanyInn, "Агент просит продлить доступ",
                $"{m.AgentName} запрашивает продление до {e.ProposedUntil:dd.MM.yyyy}. Права остаются прежними.", e.OccurredAt, mandateId: m.Id)],
        MandateStatus.Active when e.Change == MandateChange.RenewalConfirmed =>
            [new Notification(RecipientRole.Agent, m.AgentId, "Клиент продлил доступ",
                $"Доступ продлён до {m.ValidUntil.ToOffset(TimeSpan.FromHours(3)):dd.MM.yyyy}. Сохранены права: {RightsText(m.Rights)}.", e.OccurredAt, mandateId: m.Id)],
        MandateStatus.Active when e.Change == MandateChange.RenewalDeclined =>
            [new Notification(RecipientRole.Agent, m.AgentId, "Клиент отклонил продление",
                $"Доступ действует до {m.ValidUntil:dd.MM.yyyy}.", e.OccurredAt, mandateId: m.Id)],
        MandateStatus.Pending => [new Notification(RecipientRole.Client, m.CompanyInn, "Агент просит доступ",
            $"{m.AgentName} ({m.AgentOrganization}) хочет готовить для вас заявки на кредит. За оформление агент получает вознаграждение от банка.", e.OccurredAt, mandateId: m.Id)],
        MandateStatus.Active => [new Notification(RecipientRole.Agent, m.AgentId, "Клиент подтвердил доступ",
            $"Клиент с ИНН {m.CompanyInn} разрешил {RightsText(m.Rights)} до {m.ValidUntil.ToOffset(TimeSpan.FromHours(3)):dd.MM.yyyy}.", e.OccurredAt, mandateId: m.Id)],
        MandateStatus.Revoked => [new Notification(RecipientRole.Agent, m.AgentId, m.ConfirmedAt is null ? "Клиент отклонил запрос доступа" : "Клиент отозвал доступ",
            $"Клиент с ИНН {m.CompanyInn}.", e.OccurredAt, mandateId: m.Id)],
        _ => [],
    };

    public static IEnumerable<Notification> For(AgentMandate m, MandateTermsChanged change)
    {
        var until = change.NewUntil.ToOffset(TimeSpan.FromHours(3));
        var term = change.NewUntil == change.OldUntil ? $"Доступ до {until:dd.MM.yyyy}."
            : $"Дата окончания изменилась с {change.OldUntil.ToOffset(TimeSpan.FromHours(3)):dd.MM.yyyy} на {until:dd.MM.yyyy}.";
        var text = $"{change.Actor} изменил доступ. Прежние права: {RightsText(change.Before)}. Новые права: {RightsText(change.After)}. {term} Черновики сохранены.";
        return [
            new Notification(RecipientRole.Agent, m.AgentId, "Клиент изменил доступ", text, change.OccurredAt, mandateId: m.Id),
            new Notification(RecipientRole.Client, m.CompanyInn, "Изменены права агента", text, change.OccurredAt, mandateId: m.Id),
        ];
    }

    private static string RightsText(MandateRights rights)
    {
        var actions = new List<string>();
        if (rights.HasFlag(MandateRights.ViewApplications)) actions.Add("просматривать заявки");
        if (rights.HasFlag(MandateRights.PrepareApplications)) actions.Add("готовить заявки");
        if (rights.HasFlag(MandateRights.UploadDocuments)) actions.Add("загружать документы");
        return string.Join(", ", actions);
    }
}
