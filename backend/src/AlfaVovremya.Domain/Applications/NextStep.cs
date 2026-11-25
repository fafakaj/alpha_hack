namespace AlfaVovremya.Domain.Applications;

/// <summary>За кем сейчас ход.</summary>
public enum Turn
{
    Agent,
    Client,
    Bank,

    /// <summary>Заявка завершена: ходить некому.</summary>
    Nobody,
}

/// <summary>Действие, которое может сделать смотрящий: по коду интерфейс показывает нужную кнопку.</summary>
public enum StepAction
{
    None,
    SendDraft,
    FixDraft,
    ConfirmDraft,
    UploadDocuments,
    AcceptOffer,
    SignContract,
    ApplyAgain,
    Decide,
    SecondSignature,
    RetryPipeline,
}

/// <summary>Чей ход и что делать. Yours — действие доступно тому, для кого посчитан шаг.</summary>
public sealed record NextStep(Turn Turn, bool Yours, StepAction Action, string Title, string Hint);

/// <summary>
/// Следующий шаг заявки глазами клиента, агента и банка. Считает сервер по статусу и журналу, поэтому у всех ролей одна правда:
/// «чей ход» у трёх ролей всегда совпадает, отличаются только текст и доступное действие.
/// Внутренней оценки банка (балл, PD, грейд) в текстах нет.
/// </summary>
public static class NextSteps
{
    /// <param name="viewer">Client, Agent или Underwriter (банк).</param>
    public static NextStep For(LoanApplication a, ActorRole viewer, DateTimeOffset now)
    {
        if (viewer == ActorRole.System) throw new ArgumentOutOfRangeException(nameof(viewer), viewer, "Шаг считается для человека");
        if (a.OfferExpired(now))
            return Step(Turn.Client, viewer, StepAction.ApplyAgain, "Срок предложения истёк",
                client: "Подайте заявку заново — условия пересчитаем по свежим данным.",
                agent: "Предложение банка больше не действует. Подготовьте клиенту новую заявку.",
                bank: "Оферта просрочена: клиент должен подать заявку заново.");
        if (a.IsStalled)
            return Step(Turn.Bank, viewer, StepAction.RetryPipeline, "Проверка задерживается",
                client: "Банк уже видит заявку и продолжит её — ничего делать не нужно.",
                agent: "Банк уже видит заявку и продолжит её — ничего делать не нужно.",
                bank: $"Конвейер остановлен: {a.StallReason}. Перезапустите шаг.");

        switch (a.Status)
        {
            case ApplicationStatus.Draft when ReturnedComment(a) is { } comment:
                return Step(Turn.Agent, viewer, StepAction.FixDraft, "Клиент вернул заявку",
                    client: "Агент исправит условия и отправит заявку снова.",
                    agent: $"{comment}. Исправьте условия и отправьте клиенту снова.",
                    bank: "Заявка ещё не отправлена в банк.");
            case ApplicationStatus.Draft:
                return Step(Turn.Agent, viewer, StepAction.SendDraft, "Черновик",
                    client: "Агент готовит заявку. В банк она не отправлена.",
                    agent: "Проверьте условия и отправьте клиенту на подтверждение.",
                    bank: "Заявка ещё не отправлена в банк.");
            case ApplicationStatus.AwaitingClient:
                return Step(Turn.Client, viewer, StepAction.ConfirmDraft, "Нужно подтверждение клиента",
                    client: "Проверьте условия и подтвердите заявку, верните её агенту или отклоните.",
                    agent: "Клиент проверяет условия. Согласия и подтверждение даёт только он.",
                    bank: "Заявка ещё не отправлена в банк.");
            case ApplicationStatus.Submitted or ApplicationStatus.Validation or ApplicationStatus.Enrichment or ApplicationStatus.Scoring:
                return Step(Turn.Bank, viewer, StepAction.None, "Банк проверяет заявку",
                    client: "Ничего делать не нужно — статус обновится сам.",
                    agent: "Ничего делать не нужно — статус обновится сам.",
                    bank: "Конвейер обрабатывает заявку сам.");
            case ApplicationStatus.NeedInfo:
                var what = a.InfoRequest is { ByAnalyst: true } asked ? asked.What.TrimEnd('.') : "Выписка по счёту за 6 месяцев: выгрузка 1С (.txt) или CSV";
                return Step(Turn.Client, viewer, StepAction.UploadDocuments, "Банк просит документы",
                    client: $"{what}. Загрузите в карточке заявки.",
                    // Документ по запросу банка агент загружает наравне с клиентом
                    agent: $"{what}. Загрузите сами или попросите клиента.",
                    bank: $"Ждём документы: {what}.",
                    agentActs: a.Channel == ApplicationChannel.Agent);
            case ApplicationStatus.ManualReview when a.PendingDecision is { } pending:
                return Step(Turn.Bank, viewer, StepAction.SecondSignature, "Решение на второй подписи",
                    client: "Заявку смотрит кредитный аналитик. Если понадобятся документы — попросим.",
                    agent: "Заявку смотрит кредитный аналитик. Если понадобятся документы — банк попросит.",
                    bank: $"Решение предложил {pending.ProposedBy}: нужна подпись другого сотрудника.");
            case ApplicationStatus.ManualReview:
                return Step(Turn.Bank, viewer, StepAction.Decide, "Заявку смотрит аналитик",
                    client: "Если понадобятся документы — попросим.",
                    agent: "Если понадобятся документы — банк попросит.",
                    bank: "Примите решение или запросите документы.");
            case ApplicationStatus.Approved or ApplicationStatus.CounterOffer:
                return Step(Turn.Client, viewer, StepAction.AcceptOffer, a.Status == ApplicationStatus.Approved ? "Кредит одобрен" : "Банк предлагает другие условия",
                    client: "Посмотрите условия: примите их или откажитесь.",
                    agent: "Решение за клиентом: помогите разобраться в условиях.",
                    bank: "Клиент решает, принять ли условия.");
            case ApplicationStatus.OfferAccepted:
                return Step(Turn.Client, viewer, StepAction.SignContract, "Осталось подписать договор",
                    client: "Подпишите договор в карточке заявки.",
                    agent: "Договор подписывает только клиент.",
                    bank: "Ждём подпись клиента.");
            case ApplicationStatus.Signing:
                return Step(Turn.Bank, viewer, StepAction.None, "Регистрируем договор",
                    client: "Деньги скоро будут на счёте.", agent: "Деньги скоро будут на счёте клиента.", bank: "Выдача идёт автоматически.");
            case ApplicationStatus.Disbursed:
                return Step(Turn.Nobody, viewer, StepAction.None, "Деньги на счёте",
                    client: "Заявка завершена.", agent: "Заявка завершена, вознаграждение начислено.", bank: "Заявка завершена.");
            case ApplicationStatus.Rejected:
                return Step(Turn.Nobody, viewer, StepAction.None, "По заявке отказ",
                    client: "Причины и план — в карточке заявки.", agent: "Заявка завершена. Причины видит клиент.", bank: "Заявка завершена.");
            case ApplicationStatus.Cancelled:
                return Step(Turn.Nobody, viewer, StepAction.None, "Заявка отменена",
                    client: "Если деньги ещё нужны — подайте новую.", agent: "Если клиенту ещё нужны деньги — подготовьте новую.", bank: "Заявка завершена.");
            default:
                throw new InvalidOperationException($"Нет следующего шага для статуса {a.Status}");
        }
    }

    private static NextStep Step(Turn turn, ActorRole viewer, StepAction action, string title, string client, string agent, string bank, bool agentActs = false)
    {
        var yours = action != StepAction.None && (viewer, turn) switch
        {
            (ActorRole.Client, Turn.Client) => true,
            (ActorRole.Agent, Turn.Agent) => true,
            (ActorRole.Agent, Turn.Client) => agentActs,
            (ActorRole.Underwriter, Turn.Bank) => true,
            _ => false,
        };
        return new NextStep(turn, yours, yours ? action : StepAction.None, title, viewer switch
        {
            ActorRole.Client => client,
            ActorRole.Agent => agent,
            _ => bank,
        });
    }

    /// <summary>Комментарий клиента, если последним действием с черновиком был возврат и агент его ещё не исправил.</summary>
    private static string? ReturnedComment(LoanApplication a) =>
        a.History.MaxBy(h => h.At) is { From: ApplicationStatus.AwaitingClient, To: ApplicationStatus.Draft, Role: ActorRole.Client } returned
            ? (returned.Note ?? "Клиент вернул заявку").TrimEnd('.')
            : null;
}
