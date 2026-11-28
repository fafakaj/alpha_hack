using System.Globalization;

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
    CheckContact,
}

/// <summary>Чей ход и что делать. Yours — действие доступно тому, для кого посчитан шаг.</summary>
public sealed record NextStep(Turn Turn, bool Yours, StepAction Action, string Title, string Hint);

/// <summary>Наблюдаемые условия предложения. Неизвестные значения оставляем пустыми.</summary>
public sealed record ProposedLoanTerms(decimal? RequestedAmount, decimal? OfferedAmount, int? RequestedMonths, int? OfferedMonths);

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
        var step = StageStep(a, viewer, now);
        if (viewer != ActorRole.Agent) return step;
        var last = a.LatestContactEvent();
        if (last?.Contact is null && last?.ContactClosed != true) return step;
        // Контакт не снимает обязательные действия по оферте, документам, сбою или второй подписи.
        var observation = a.CurrentCollateralReview();
        var waiting = BankMessage.EffectiveFinding(observation) is null or CollateralFinding.AwaitBank
            || (observation?.CollateralFinding == CollateralFinding.ClarifyMessage && (ApplicationReference.TimingQuestion(observation.Note!) is not null
                || (last.Contact is not null && ApplicationReference.IsDecisionToVerify(observation.Note!))));
        var canShowContact = waiting && !a.IsStalled && a.PendingDecision is null && !a.OfferExpired(now)
            && step.Action is (StepAction.None or StepAction.CheckContact) && a.Status is (ApplicationStatus.ManualReview or ApplicationStatus.Submitted
                or ApplicationStatus.Validation or ApplicationStatus.Enrichment or ApplicationStatus.Scoring);
        if (last.Contact is not { } contact)
            return canShowContact ? new(Turn.Bank, false, StepAction.None, "Ожидание завершено", "Агент завершил договорённость. Следите за новым событием по заявке.") : step;
        var follow = contact.ForAgent(now);
        return canShowContact ? follow : step with { Hint = $"{step.Hint} {follow.Hint}" };
    }

    private static NextStep StageStep(LoanApplication a, ActorRole viewer, DateTimeOffset now)
    {
        if (viewer == ActorRole.System) throw new ArgumentOutOfRangeException(nameof(viewer), viewer, "Шаг считается для человека");
        if (a.OfferExpired(now))
            return Step(Turn.Client, viewer, StepAction.ApplyAgain, "Срок предложения истёк",
                client: "Подайте заявку заново — условия пересчитаем по свежим данным.",
                agent: "Срок оферты прошёл. Уточните у клиента, ещё ли нужны деньги, прежде чем готовить новую заявку.",
                bank: "Оферта просрочена: клиент должен подать заявку заново.");
        if (a.IsStalled)
            return Step(Turn.Bank, viewer, StepAction.RetryPipeline, "Проверка задерживается",
                client: "Банк уже видит заявку и продолжит её — ничего делать не нужно.",
                agent: "Проверка остановилась. Следующий ход у банка. Уточните у ответственного сотрудника срок возобновления.",
                bank: $"Конвейер остановлен: {a.StallReason}. Перезапустите шаг.");

        switch (a.Status)
        {
            case ApplicationStatus.Draft when a.Channel == ApplicationChannel.Direct:
                return Step(Turn.Client, viewer, StepAction.ConfirmDraft, "Ваш черновик", client: "Проверьте условия и отправьте заявку в банк.",
                    agent: "Заявку готовит клиент.", bank: "Заявка ещё не отправлена в банк.");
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
                    agent: $"У клиента редакция {a.DraftRevision}. Подтверждение даёт клиент. Если договорились о сроке ответа, проверьте решение в эту дату.",
                    bank: "Заявка ещё не отправлена в банк.");
            case ApplicationStatus.Submitted or ApplicationStatus.Validation or ApplicationStatus.Enrichment or ApplicationStatus.Scoring:
                return Step(Turn.Bank, viewer, StepAction.None, "Банк проверяет заявку",
                    client: "Ничего делать не нужно — статус обновится сам.",
                    agent: "Ничего делать не нужно — статус обновится сам.",
                    bank: "Конвейер обрабатывает заявку сам.");
            case ApplicationStatus.NeedInfo:
                var what = a.InfoRequest switch
                {
                    { ByAnalyst: true } asked => asked.What.TrimEnd('.'),
                    { ByAnalyst: false } => "Выписка по счёту за 6 месяцев: выгрузка 1С (.txt) или CSV",
                    null => null,
                };
                if (a.Channel == ApplicationChannel.Agent && a.InfoRequest is { ByAnalyst: true }
                    && StatementReview.MentionsAccountStatement(what))
                {
                    var documentStep = ReviewDocumentRequest(viewer, what, true);
                    var advice = StatementReview.Advice(a, what!, false, false, out var needsUpload);
                    if (needsUpload) return viewer == ActorRole.Agent ? documentStep with { Hint = advice } : documentStep;
                    if (what!.Contains(" и ", StringComparison.OrdinalIgnoreCase) || what.Contains(';') || what.Contains('\n') || what.Contains(','))
                        return viewer == ActorRole.Agent ? documentStep with { Hint = advice + " Сверьте и остальные требования исходного запроса." } : documentStep;
                    return Step(Turn.Agent, viewer, StepAction.None, "Сверить запрос на выписку", client: "Агент сверяет запрос с комплектом заявки.",
                        agent: advice, bank: "При необходимости уточните требуемый период и получение файлов.");
                }
                return ReviewDocumentRequest(viewer, what, a.Channel == ApplicationChannel.Agent);
            case ApplicationStatus.ManualReview when a.PendingDecision is { } pending:
                return Step(Turn.Bank, viewer, StepAction.SecondSignature, "Решение на второй подписи",
                    client: "Заявку смотрит кредитный аналитик. Если понадобятся документы — попросим.",
                    agent: "Заявку смотрит кредитный аналитик. Если понадобятся документы — банк попросит.",
                    bank: $"Решение предложил {pending.ProposedBy}: нужна подпись другого сотрудника.");
            case ApplicationStatus.ManualReview:
                var finding = a.CurrentCollateralReview();
                var bankMessage = finding?.Note?.TrimEnd('.');
                var effective = BankMessage.EffectiveFinding(finding);
                if (effective == CollateralFinding.RequiredDocument)
                    return Step(a.Channel == ApplicationChannel.Agent ? Turn.Agent : Turn.Client, viewer, StepAction.CheckContact,
                        "Сверить запрошенный документ", client: $"Банк запросил документ: {bankMessage}. Проверьте комплект.",
                        agent: $"Запрос по заявке: {bankMessage}. Проверьте, какую версию банк уже получил. Если файла не хватает, согласуйте передачу с клиентом.",
                        bank: "Ожидается сверка комплекта по запросу.");
                if (effective == CollateralFinding.RequiredStatement)
                {
                    if (StatementReview.ReceivedForRequest(a, finding!))
                        return Step(Turn.Bank, viewer, StepAction.Decide, "Получение запрошенной выписки подтверждено",
                            client: "Банк подтвердил получение файла за запрошенный период.",
                            agent: "По всем указанным счетам и периоду есть подтверждение банка после запроса. Дождитесь результата рассмотрения.",
                            bank: "Проверьте содержание полученных файлов и продолжите рассмотрение.");
                    var responsible = a.Channel == ApplicationChannel.Agent ? Turn.Agent : Turn.Client;
                    var advice = StatementReview.Advice(a, bankMessage!, false, false, out _);
                    return Step(responsible, viewer, StepAction.CheckContact, "Проверить запрошенную выписку",
                        client: "Банк запросил выписку. Сверьте вид документа и уже переданные файлы.",
                        agent: advice + " Уточните вид выписки и сверьте с подтверждённым получением до повторной передачи.",
                        bank: "Ожидается сверка запрошенной выписки. При необходимости укажите счёт и период в запросе документов.");
                }
                var optionalStatement = finding?.CollateralFinding == CollateralFinding.OptionalStatement;
                var statementNote = finding?.CollateralFinding == CollateralFinding.ClarifyMessage && StatementReview.ReportsStatementUpload(bankMessage);
                if (optionalStatement || statementNote)
                {
                    var turn = a.Channel == ApplicationChannel.Agent ? Turn.Agent : Turn.Client;
                    var advice = StatementReview.Advice(a, bankMessage!, statementNote, optionalStatement, out _);
                    return Step(turn, viewer, StepAction.None, optionalStatement ? "Банк рекомендует приложить выписку" : "Сверить сведения о выписке",
                        client: advice, agent: advice, bank: "При необходимости подтвердите получение конкретного файла и уточните период.");
                }
                if (finding?.CollateralFinding == CollateralFinding.LargerAmount)
                    return Step(Turn.Client, viewer, StepAction.None, "Банк сообщил о возможности увеличить сумму",
                        client: "Хватает ли вам доступной суммы или вы хотите узнать условия увеличения лимита?",
                        agent: $"Сообщение банка: {bankMessage}. Спросите клиента: «Вам хватает доступной суммы или узнать условия увеличения лимита?» Если хватает, завершите обсуждение увеличения.",
                        bank: "Клиент решает, нужны ли ему условия на большую сумму.");
                if (effective == CollateralFinding.AwaitBank)
                    return Step(Turn.Bank, viewer, StepAction.Decide, "Идёт проверка банка",
                        client: "Дождитесь сообщения банка.",
                        agent: $"Сообщение банка: {bankMessage}. Дождитесь результата. Срок ответа в карточке не указан. Проверьте указанный банком канал; дата следующей внутренней проверки определяется отдельно.",
                        bank: "Сообщите результат проверки или запросите недостающие сведения.");
                if (finding?.CollateralFinding == CollateralFinding.ClarifyMessage && ApplicationReference.IsDecisionToVerify(bankMessage!))
                    return Step(a.Channel == ApplicationChannel.Agent ? Turn.Agent : Turn.Bank, viewer,
                        a.Channel == ApplicationChannel.Agent ? StepAction.CheckContact : StepAction.Decide, "Сверить заявку, к которой относится ответ",
                        client: "Принадлежность решения требует проверки.", agent: ApplicationReference.Question(a, bankMessage!),
                        bank: "Сверьте номер заявки, заявителя и официальный статус.");
                if (finding?.CollateralFinding == CollateralFinding.ClarifyMessage && ApplicationReference.TimingQuestion(bankMessage!) is { } timingQuestion)
                    return Step(a.Channel == ApplicationChannel.Agent ? Turn.Agent : Turn.Bank, viewer,
                        a.Channel == ApplicationChannel.Agent ? StepAction.CheckContact : StepAction.Decide, "Уточнить начало срока",
                        client: "Записан относительный срок ответа.", agent: $"Запись по заявке «{finding.Note}». {timingQuestion}",
                        bank: "Уточните время договорённости и канал ответа.");
                if (finding?.CollateralFinding == CollateralFinding.ClarifyMessage)
                    return Step(Turn.Bank, viewer, StepAction.Decide, "Уточнить сообщение у аналитика",
                        client: "Банк уточняет следующий шаг.",
                        agent: $"Сообщение банка: {bankMessage}. Сверьте его с этапом заявки. Какой следующий шаг подтвердил аналитик?",
                        bank: "Уточните действие по заявке и зафиксируйте подтверждённый результат.");
                if (finding?.CollateralFinding is CollateralFinding.LowerValuation or CollateralFinding.CoverageShortfall)
                {
                    var advice = finding.CollateralFinding == CollateralFinding.LowerValuation
                        ? "Уточните у аналитика: требуется ли дополнительное обеспечение при принятой банком оценке?"
                        : "Попросите аналитика проверить варианты покрытия: примет ли банк по этой заявке поручительство регионального гарантийного фонда или гарантию Корпорации МСП?";
                    var title = finding.CollateralFinding == CollateralFinding.LowerValuation
                        ? "Банк снизил оценку залога" : "Банк подтвердил нехватку обеспечения";
                    var message = finding.Note!.TrimEnd('.');
                    return Step(Turn.Bank, viewer, StepAction.Decide, title,
                        client: $"Сообщение банка: {message}. Варианты уточняет кредитный специалист.",
                        agent: $"Ход у банка. Сообщение аналитика: {message}. {advice}",
                        bank: $"Ваше сообщение: {message}. Уточните условия покрытия и сообщите их участникам сделки.");
                }
                if (finding is null && a.Channel == ApplicationChannel.Agent && a.HasBankStatement)
                {
                    // Загрузка возвращает заявку из NEED_INFO к аналитику. Запрос относится только к этому переходу.
                    var transitions = a.History.Where(e => e.From != e.To).OrderByDescending(e => e.At).Take(2).ToArray();
                    if (transitions is [{ From: ApplicationStatus.NeedInfo, To: ApplicationStatus.ManualReview },
                        { To: ApplicationStatus.NeedInfo, Role: ActorRole.Underwriter, Note: { } request }]
                        && StatementReview.MentionsAccountStatement(request))
                        return Step(Turn.Bank, viewer, StepAction.Decide, "Банк сверяет ответ на запрос выписки",
                            client: "Файл загружен в заявку. Банк проверяет комплект.",
                            agent: StatementReview.Advice(a, request.TrimEnd('.'), false, false, out _),
                            bank: "Сверьте период и файл с исходным запросом, затем отметьте получение нужной версии.");
                }
                return Step(Turn.Bank, viewer, StepAction.Decide, "Заявку смотрит аналитик",
                    client: "Если понадобятся документы — попросим.",
                    agent: "Если понадобятся документы — банк попросит.",
                    bank: "Примите решение или запросите документы.");
            case ApplicationStatus.Approved or ApplicationStatus.CounterOffer:
                var offer = a.Decision?.Offer;
                return ReviewOffer(viewer, a.Status == ApplicationStatus.CounterOffer,
                    new(a.Amount, offer?.Amount, a.TermMonths, offer?.TermMonths));
            case ApplicationStatus.OfferAccepted:
                return Step(Turn.Client, viewer, StepAction.SignContract, "Осталось подписать договор",
                    client: "Подпишите договор в карточке заявки.",
                    agent: "Договор подписывает только клиент.",
                    bank: "Ждём подпись клиента.");
            case ApplicationStatus.Signing:
                return Step(Turn.Bank, viewer, StepAction.None, "Регистрируем договор",
                    client: "Деньги скоро будут на счёте.", agent: "Договор на регистрации. Проверьте зачисление по операции выдачи и согласованной дате, если она есть.", bank: "Выдача идёт автоматически.");
            case ApplicationStatus.Disbursed:
                return Step(Turn.Nobody, viewer, StepAction.None, "Деньги на счёте",
                    client: "Заявка завершена.", agent: "Выдача зарегистрирована. Сверьте полученную сумму и начисления по фактически выданным траншам.", bank: "Заявка завершена.");
            case ApplicationStatus.Rejected:
                return Step(Turn.Nobody, viewer, StepAction.None, "По заявке отказ",
                    client: "Причины и план — в карточке заявки.", agent: "Заявка завершена. Причины видит клиент.", bank: "Заявка завершена.");
            case ApplicationStatus.Cancelled:
                return Step(Turn.Nobody, viewer, StepAction.None, "Заявка отменена",
                    client: "Если деньги ещё нужны — подайте новую.", agent: "Заявка закрыта. Завершите напоминания по ней. Для нового обращения нужно решение клиента.", bank: "Заявка завершена.");
            default:
                throw new InvalidOperationException($"Нет следующего шага для статуса {a.Status}");
        }
    }

    public static NextStep ReviewOffer(ActorRole viewer, bool counterOffer, ProposedLoanTerms terms) =>
        Step(Turn.Client, viewer, StepAction.AcceptOffer, counterOffer ? "Банк предлагает другие условия" : "Кредит одобрен",
            client: "Посмотрите условия: примите их или откажитесь.",
            agent: OfferHint(terms),
            bank: "Клиент решает, принять ли условия.");

    private static string OfferHint(ProposedLoanTerms terms)
    {
        var changes = new List<string>();
        var question = "Устраивают ли клиента платёж и остальные условия банка?";
        if (terms.RequestedAmount is decimal requested && terms.OfferedAmount is decimal offered && requested != offered)
        {
            changes.Add($"Клиент запросил {Rubles(requested)}, банк предлагает {Rubles(offered)}.");
            if (offered < requested)
            {
                changes.Add($"До запрошенной суммы не хватает {Rubles(requested - offered)}.");
                question = "Хватит ли предложенной суммы для цели клиента на этих условиях?";
            }
            else
            {
                question = "Какая сумма действительно нужна клиенту с учётом платежа?";
            }
        }
        if (terms.RequestedMonths is int original && terms.OfferedMonths is int proposed && original != proposed)
        {
            changes.Add($"Запрошенный срок — {original} мес., предложенный — {proposed} мес.");
            question = "Подойдут ли сумма и платёж при новом сроке?";
        }
        changes.Add(question);
        return string.Join(' ', changes);
    }

    private static string Rubles(decimal amount) =>
        amount.ToString("#,0.##", CultureInfo.GetCultureInfo("ru-RU")) + " ₽";

    public static NextStep ReviewDocumentRequest(ActorRole viewer, string? what, bool agentCanUpload)
    {
        if (string.IsNullOrWhiteSpace(what))
            return Step(Turn.Client, viewer, StepAction.UploadDocuments, "Банк ожидает документы",
                client: "Сверьте запрос банка перед загрузкой.",
                agent: "В карточке нет текста запроса. Сначала уточните у банка, какой документ требуется.",
                bank: "Проверьте, что клиент получил перечень документов.",
                agentActs: agentCanUpload);
        return Step(Turn.Client, viewer, StepAction.UploadDocuments, "Банк просит документы",
            client: $"{what}. Загрузите в карточке заявки.",
            agent: agentCanUpload
                ? $"Банк запросил: {what}. Сверьте с переданным комплектом. Если подходящий файл уже отправлен, уточните у банка, что нужно исправить. Иначе организуйте передачу с учётом выданных прав."
                : $"Банк запросил: {what}. Документы передаёт клиент.",
            bank: $"Ждём документы: {what}.",
            agentActs: agentCanUpload);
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
