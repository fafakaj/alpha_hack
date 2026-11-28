using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Domain.Applications;

public enum ApplicationSource
{
    Manual,
    Radar,
    Simulator,

    /// <summary>Клиент оформляет предложение банка (J1).</summary>
    BankOffer,

    /// <summary>Досье собрал ИИ-ассистент банка вместо агента-посредника; отправляет клиент сам.</summary>
    AiAgent,
}

/// <summary>Согласия клиента. Без согласия на БКИ и ПДн заявку не отправить.</summary>
public sealed record ConsentSet(bool CreditBureau, bool PersonalData, bool TaxData)
{
    public bool CoversSubmission => CreditBureau && PersonalData && TaxData;
}

/// <summary>Кто привёл заявку: сам клиент или агент.</summary>
public enum ApplicationChannel
{
    Direct,
    Agent,
}

public enum ActorRole
{
    Client,
    Agent,
    Underwriter,

    /// <summary>Конвейер, движок решений, АБС — действие без человека.</summary>
    System,
}

/// <summary>Автор действия: имя для журнала, роль и идентификатор (ИНН клиента, ID агента, логин сотрудника).</summary>
public readonly record struct Author(string Name, ActorRole Role, string? Id = null)
{
    public static Author Of(AgentRef agent) => new(agent.Actor, ActorRole.Agent, agent.Id);
}

/// <summary>Role и ActorId надёжно различают агента, клиента и банк; у записей до агентского канала роль проставила миграция.</summary>
public sealed record ApplicationEvent(DateTimeOffset At, ApplicationStatus? From, ApplicationStatus To, string Actor, string? Note, ActorRole? Role = null, string? ActorId = null,
    CollateralFinding? CollateralFinding = null, ContactAgreement? Contact = null, bool? ContactClosed = null);

public enum CollateralFinding { LowerValuation, CoverageShortfall, Resolved, LargerAmount, AwaitBank, ClarifyMessage, OptionalStatement, RequiredStatement, RequiredDocument }

/// <summary>Условия заявки, которые готовит агент и проверяет клиент.</summary>
public sealed record DraftTerms(ProductCode Product, decimal Amount, int TermMonths, string Purpose, bool Collateral, bool Umbrella,
    Pledge? Pledge = null, IReadOnlyList<PlannedTranche>? Tranches = null, TrancheAdviceRecord? TrancheAdvice = null, Guid? OfferId = null);

/// <summary>Statement — итоги разобранной выписки (только у выписки 1С/CSV); сам файл лежит в хранилище документов.</summary>
public sealed record ApplicationDocument(Guid Id, string FileName, string ContentType, long SizeBytes, DocumentKind Kind, DateTimeOffset UploadedAt, StatementSummary? Statement = null)
{
    public DateTimeOffset? BankReceivedAt { get; private set; }
    public string? BankReceivedBy { get; private set; }

    internal void MarkReceived(string analyst, DateTimeOffset now)
    {
        BankReceivedBy = analyst;
        BankReceivedAt = now;
    }
}

/// <summary>Что банк просит у клиента, пока заявка ждёт документы: текст аналитика (ByAnalyst) или проверки полноты.</summary>
public sealed record InfoRequest(string What, bool ByAnalyst, DateTimeOffset At);

public enum DocumentKind
{
    BankStatement,
    Other,
}

public sealed record ApplicationStatusChanged(Guid ApplicationId, ApplicationStatus? From, ApplicationStatus To, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>Аналитик перезапустил задержанный шаг конвейера: нужен новый шаг для текущего статуса.</summary>
public sealed record PipelineResumed(Guid ApplicationId, ApplicationStatus Status, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>
/// Корень агрегата «Кредитная заявка». Статус нельзя присвоить напрямую — только через поведение,
/// которое проверяет допустимость перехода и пишет историю.
/// </summary>
public sealed class LoanApplication : AggregateRoot
{
    public const string PipelineActor = "Конвейер";
    public const string EngineActor = "Движок решений";

    private readonly List<ApplicationEvent> _history = [];
    private readonly List<ApplicationDocument> _documents = [];

    private LoanApplication()
    {
        // для EF Core
        CompanyInn = Purpose = string.Empty;
        Consents = new ConsentSet(false, false, false);
    }

    public Guid Id { get; private set; }
    public long Number { get; private set; }
    public string CompanyInn { get; private set; }
    public ProductCode Product { get; private set; }
    public decimal Amount { get; private set; }
    public int TermMonths { get; private set; }
    public string Purpose { get; private set; }
    public bool Collateral { get; private set; }
    public bool Umbrella { get; private set; }

    /// <summary>Вид и оценочная стоимость залога (только у заявок с залогом).</summary>
    public CollateralType? CollateralType { get; private set; }

    public decimal? CollateralValue { get; private set; }
    public ApplicationSource Source { get; private set; }

    /// <summary>
    /// Возврат клиенту за подачу через ИИ-ассистента: доля выданной суммы. Фиксируется, когда ИИ-ассистент создаёт черновик,
    /// и не меняется, если банк позже закончит акцию. null — возврат не обещан.
    /// </summary>
    public decimal? CashbackRate { get; private set; }
    public Guid? BankOfferId { get; private set; }
    public ConsentSet Consents { get; private set; }
    public ApplicationStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public int EnrichmentAttempts { get; private set; }
    private EnrichmentSnapshot? _snapshot;
    private EnrichmentSnapshot? _archivedSnapshot;
    public EnrichmentSnapshot? Snapshot { get => _snapshot ?? _archivedSnapshot; private set => _snapshot = value; }

    public void LoadArchivedSnapshot(EnrichmentSnapshot snapshot) => _archivedSnapshot = snapshot;

    /// <summary>Ответы источников, полученные до сбоя одного из них. После успешного обогащения — пусто, всё в <see cref="Snapshot"/>.</summary>
    public PartialSnapshot? PartialSnapshot { get; private set; }
    public Decision? Decision { get; private set; }
    /// <summary>План траншей; пусто — одной суммой. Клиент подтверждает его вместе с редакцией черновика.</summary>
    public IReadOnlyList<PlannedTranche>? Tranches { get; private set; }

    /// <summary>Совет «частями или одной суммой» на момент подачи и что с ним сделали.</summary>
    public TrancheAdviceRecord? TrancheAdvice { get; private set; }
    public string? IdempotencyKey { get; private set; }

    /// <summary>
    /// Конвейер исчерпал повторы шага (dead letter): с этого момента заявка ждёт аналитика в списке «требуют внимания».
    /// Сбрасывается, когда аналитик перезапускает шаг или заявка меняет статус.
    /// </summary>
    public DateTimeOffset? StalledAt { get; private set; }

    /// <summary>Почему задержка — коротко, для клиента и аналитика: «БКИ не отвечает».</summary>
    public string? StallReason { get; private set; }

    /// <summary>Крупное ручное решение, которое ждёт второй подписи (принцип четырёх глаз).</summary>
    public PendingDecision? PendingDecision { get; private set; }
    public ApplicationChannel Channel { get; private set; }

    /// <summary>Агент, который подготовил заявку (только канал Agent).</summary>
    public string? AgentId { get; private set; }
    public string? AgentName { get; private set; }
    public string? AgentOrganization { get; private set; }

    /// <summary>
    /// Номер редакции черновика: растёт с каждой правкой агента. Клиент подтверждает ровно ту редакцию, которую видел.
    /// У заявок, поданных клиентом напрямую, — 0.
    /// </summary>
    public int DraftRevision { get; private set; }

    /// <summary>Когда заявка ушла в банк; null — черновик агента, который клиент не подтвердил.</summary>
    public DateTimeOffset? SubmittedAt { get; private set; }
    public uint Version { get; private set; }

    /// <summary>Клиент видит заявку, если она ушла в банк или агент хотя бы раз отправил её клиенту.</summary>
    public bool VisibleToClient
    {
        get
        {
            if (SubmittedAt is not null || Channel == ApplicationChannel.Direct) return true;
            if (Status == ApplicationStatus.AwaitingClient) return true;
            var sent = _history.Where(h => h.To == ApplicationStatus.AwaitingClient).Max(h => (DateTimeOffset?)h.At);
            return sent.HasValue && (Status != ApplicationStatus.Draft ||
                !_history.Any(h => h.At >= sent.Value && h.Role == ActorRole.Agent && h.To == ApplicationStatus.Draft));
        }
    }

    public IReadOnlyList<ApplicationEvent> History => _history;
    public IReadOnlyList<ApplicationDocument> Documents => _documents;

    public bool IsInPipeline => StatusTransitions.Automatic.Contains(Status);
    public bool IsStalled => StalledAt is not null && IsInPipeline;
    /// <summary>
    /// Запрос документов, на который клиент ещё не ответил. Хранится в журнале: переход в NEED_INFO с текстом,
    /// что нужно, и тем, кто просит, — отдельная колонка не нужна.
    /// </summary>
    public InfoRequest? InfoRequest =>
        Status == ApplicationStatus.NeedInfo
        && _history.Where(h => h.To == ApplicationStatus.NeedInfo && h.From != ApplicationStatus.NeedInfo).MaxBy(h => h.At) is { } asked
            ? new InfoRequest(asked.Note ?? "Нужны дополнительные документы", asked.Actor != PipelineActor, asked.At)
            : null;

    public bool HasBankStatement => _documents.Any(d => d.Kind == DocumentKind.BankStatement);

    /// <summary>Последняя разобранная выписка: по ней считаем поток, если банк не видит счёт клиента.</summary>
    public StatementSummary? ParsedStatement => _documents.LastOrDefault(d => d.Statement is not null)?.Statement;

    /// <summary>
    /// Данные для скоринга: снимок источников, а у клиента другого банка счёт — из загруженной выписки.
    /// Так DSCR и лимит считаются по фактическому потоку, а не по отраслевой оценке.
    /// </summary>
    public EnrichmentSnapshot? ScoringBorrower =>
        Snapshot is { Account.HasStatements: false } snapshot && ParsedStatement is { } statement
            ? snapshot with { Account = statement.ToAccountProfile() }
            : Snapshot;
    public Pledge? Pledge => CollateralType is { } type && CollateralValue is { } value ? new Pledge(type, value) : null;
    public LoanRequest Request => new(Product, Amount, TermMonths, Collateral, Umbrella, Pledge);

    public static LoanApplication Submit(
        Inn companyInn,
        ProductCode product,
        decimal amount,
        int termMonths,
        string purpose,
        bool collateral,
        bool umbrella,
        ConsentSet consents,
        ApplicationSource source,
        string actor,
        string? idempotencyKey,
        DateTimeOffset now,
        Pledge? pledge = null,
        IReadOnlyList<PlannedTranche>? tranches = null,
        Guid? bankOfferId = null)
    {
        var catalogProduct = ProductCatalog.Get(product);
        catalogProduct.EnsureTermsAllowed(amount, termMonths);
        if (!consents.CoversSubmission)
            throw new DomainException("Для отправки заявки нужны согласия на запрос в БКИ, обработку ПДн и получение данных ФНС");
        var application = new LoanApplication
        {
            Id = Guid.CreateVersion7(now),
            CompanyInn = companyInn.Value,
            Source = source,
            BankOfferId = bankOfferId,
            Consents = consents,
            Status = ApplicationStatus.Submitted,
            CreatedAt = now,
            UpdatedAt = now,
            SubmittedAt = now,
            IdempotencyKey = idempotencyKey,
        };
        application.ApplyTerms(new DraftTerms(product, amount, termMonths, purpose, collateral, umbrella, pledge, tranches));
        var note = source == ApplicationSource.Radar ? "Из карточки радара в ленте" : null;
        application._history.Add(new ApplicationEvent(now, null, ApplicationStatus.Submitted, actor, note, ActorRole.Client, application.ClientId));
        application.Raise(new ApplicationStatusChanged(application.Id, null, ApplicationStatus.Submitted, now));
        return application;
    }

    private void ApplyTerms(DraftTerms terms)
    {
        var product = ProductCatalog.Get(terms.Product);
        product.EnsureTermsAllowed(terms.Amount, terms.TermMonths);
        if (string.IsNullOrWhiteSpace(terms.Purpose) || terms.Purpose.Length > 200)
            throw new DomainException("Укажите цель кредита (до 200 символов)");
        product.EnsureCollateralAllowed(terms.Collateral, terms.Pledge);
        var withCollateral = terms.Collateral || product.Collateral == CollateralPolicy.Required;
        Product = terms.Product;
        Amount = terms.Amount;
        TermMonths = terms.TermMonths;
        Purpose = terms.Purpose.Trim();
        Collateral = withCollateral;
        CollateralType = withCollateral ? terms.Pledge!.Type : null;
        CollateralValue = withCollateral ? terms.Pledge!.Value : null;
        Umbrella = terms.Umbrella;
        Tranches = TranchePlan.Validated(terms.Product, terms.Amount, terms.TermMonths, terms.Tranches);
    }

    /// <summary>Записать показанный совет и что с ним сделали: применили, изменили, отклонили. Отказ агента — с причиной.</summary>
    public void RecordTrancheAdvice(TrancheAdviceRecord record, Author author, DateTimeOffset now)
    {
        if (author.Role == ActorRole.Agent && record.Choice == TrancheAdviceChoice.Declined && string.IsNullOrWhiteSpace(record.Reason))
            throw new DomainException("Напишите, почему совет не подошёл");
        TrancheAdvice = record;
        Log(new ApplicationEvent(now, Status, Status, author.Name, $"Совет «{record.AdviceText}»: {record.ChoiceText}{(record.Reason is { Length: > 0 } r ? $" — {r}" : "")}", author.Role, author.Id));
    }

    // ---------- Черновик агента: готовит агент, подтверждает клиент ----------

    public static LoanApplication CreateDraft(Inn companyInn, AgentRef agent, DraftTerms terms, string? idempotencyKey, DateTimeOffset now)
    {
        var draft = new LoanApplication
        {
            Id = Guid.CreateVersion7(now),
            CompanyInn = companyInn.Value,
            Channel = ApplicationChannel.Agent,
            AgentId = agent.Id,
            AgentName = agent.Name,
            AgentOrganization = agent.Organization,
            DraftRevision = 1,
            Source = terms.OfferId.HasValue ? ApplicationSource.BankOffer : ApplicationSource.Manual,
            BankOfferId = terms.OfferId,
            Status = ApplicationStatus.Draft,
            CreatedAt = now,
            UpdatedAt = now,
            IdempotencyKey = idempotencyKey,
        };
        draft.ApplyTerms(terms);
        draft._history.Add(new ApplicationEvent(now, null, ApplicationStatus.Draft, agent.Actor, "Агент создал черновик", ActorRole.Agent, agent.Id));
        if (terms.TrancheAdvice is { } advice) draft.RecordTrancheAdvice(advice, Author.Of(agent), now);
        return draft;
    }

    /// <summary>
    /// Агент меняет условия. Заявка, уже отправленная клиенту, возвращается в черновик: клиент не подтвердит то, чего не видел.
    /// </summary>
    public static LoanApplication CreateClientDraft(Inn inn, Guid id, DraftTerms terms, ApplicationSource source, string actor, DateTimeOffset now)
    {
        var draft = new LoanApplication { Id = id, CompanyInn = inn.Value, Channel = ApplicationChannel.Direct,
            Status = ApplicationStatus.Draft, Source = source, DraftRevision = 1, BankOfferId = terms.OfferId,
            CreatedAt = now, UpdatedAt = now };
        draft.ApplyTerms(terms);
        draft.Log(new ApplicationEvent(now, null, ApplicationStatus.Draft, actor, "Клиент сохранил черновик", ActorRole.Client, draft.ClientId));
        if (terms.TrancheAdvice is { } advice) draft.RecordTrancheAdvice(advice, draft.Client(actor), now);
        return draft;
    }

    /// <summary>Обещать возврат за подачу через ИИ-ассистента. Только черновику, который собрал ИИ-ассистент, и только один раз.</summary>
    public void PromiseCashback(decimal rate)
    {
        if (Channel != ApplicationChannel.Direct || Status != ApplicationStatus.Draft || Source != ApplicationSource.AiAgent)
            throw new DomainException("Возврат обещается только черновику ИИ-ассистента");
        if (rate is <= 0 or > 0.05m) throw new DomainException("Доля возврата вне допустимых границ");
        CashbackRate ??= rate;
    }

    public void EditClientDraft(int revision, DraftTerms terms, string actor, DateTimeOffset now)
    {
        if (Channel != ApplicationChannel.Direct || Status != ApplicationStatus.Draft || DraftRevision != revision)
            throw new StaleVersionException("Черновик изменился. Проверьте текущую редакцию.");
        if (terms.OfferId != BankOfferId) throw new DomainException("Источник черновика нельзя изменить");
        ApplyTerms(terms);
        DraftRevision++;
        UpdatedAt = now;
        TrancheAdvice = null;
        Log(new ApplicationEvent(now, Status, Status, actor, "Клиент изменил условия", ActorRole.Client, ClientId));
        if (terms.TrancheAdvice is { } advice) RecordTrancheAdvice(advice, Client(actor), now);
    }

    public void UpdateDraft(AgentRef agent, DraftTerms terms, DateTimeOffset now)
    {
        EnsureOwnAgent(agent);
        if (!StatusTransitions.NotSent.Contains(Status))
            throw new DomainException("Клиент уже подтвердил заявку — изменить её нельзя");
        var previous = new DraftTerms(Product, Amount, TermMonths, Purpose, Collateral, Umbrella, Pledge, Tranches);
        if (terms.OfferId.HasValue && terms.OfferId != BankOfferId)
            throw new DomainException("Привязать другое предложение к готовому черновику нельзя");
        ApplyTerms(terms);
        TrancheAdvice = null;
        DraftRevision++;
        UpdatedAt = now;
        if (Status == ApplicationStatus.AwaitingClient)
            MoveTo(ApplicationStatus.Draft, Author.Of(agent), "Агент забрал заявку и изменил условия", now);
        else
            Log(new ApplicationEvent(now, Status, Status, agent.Actor, "Агент изменил условия", ActorRole.Agent, agent.Id));

        void RecordChange(string field, string before, string after)
        {
            if (before != after)
                Log(new ApplicationEvent(now, Status, Status, agent.Actor,
                    $"Изменения: редакция {DraftRevision}, {field}: {before} → {after}", ActorRole.Agent, agent.Id));
        }

        RecordChange("продукт", ProductCatalog.Get(previous.Product).Name, ProductCatalog.Get(Product).Name);
        RecordChange("сумма, ₽", previous.Amount.ToString("0.##"), Amount.ToString("0.##"));
        RecordChange("срок, мес.", previous.TermMonths.ToString(), TermMonths.ToString());
        RecordChange("цель", previous.Purpose, Purpose);
        RecordChange("залог", PledgeDescription(previous.Pledge), PledgeDescription(Pledge));
        RecordChange("поручительство", previous.Umbrella ? "да" : "нет", Umbrella ? "да" : "нет");
        var beforePlan = previous.Tranches ?? [];
        var afterPlan = Tranches ?? [];
        for (var i = 0; i < Math.Max(beforePlan.Count, afterPlan.Count); i++)
        {
            var before = beforePlan.ElementAtOrDefault(i);
            var after = afterPlan.ElementAtOrDefault(i);
            var prefix = $"транш {i + 1}";
            RecordChange($"{prefix}, сумма, ₽", before?.Amount.ToString("0.##") ?? "—", after?.Amount.ToString("0.##") ?? "—");
            RecordChange($"{prefix}, месяц выдачи", before?.Month.ToString() ?? "—", after?.Month.ToString() ?? "—");
            RecordChange($"{prefix}, цель", before?.Purpose ?? "", after?.Purpose ?? "");
            RecordChange($"{prefix}, документ", before?.Document ?? "", after?.Document ?? "");
        }
        if (terms.TrancheAdvice is { } advice) RecordTrancheAdvice(advice, Author.Of(agent), now);
    }

    private static string PledgeDescription(Pledge? pledge) => pledge is null ? "без залога"
        : $"{(pledge.Type == Domain.Products.CollateralType.RealEstate ? "недвижимость" : "оборудование")}, {pledge.Value:0.##} ₽";

    public void SendToClient(AgentRef agent, DateTimeOffset now, string? acknowledgement = null)
    {
        EnsureOwnAgent(agent);
        MoveTo(ApplicationStatus.AwaitingClient, Author.Of(agent), acknowledgement ?? "Отправлена клиенту на подтверждение", now);
    }

    /// <summary>Агент удаляет свой черновик. Отправленную клиенту заявку отклоняет сам клиент.</summary>
    public void DeleteDraft(AgentRef agent, DateTimeOffset now)
    {
        EnsureOwnAgent(agent);
        if (Status != ApplicationStatus.Draft)
            throw new DomainException("Удалить можно только черновик");
        MoveTo(ApplicationStatus.Cancelled, Author.Of(agent), "Агент удалил черновик", now);
    }

    /// <summary>Клиент подтверждает заявку агента и сам даёт согласия: с этого момента она в банке.</summary>
    /// <param name="revision">Редакция, которую клиент видел на экране. Другая — 409: агент успел изменить условия.</param>
    public void ConfirmByClient(ConsentSet consents, int revision, string actor, DateTimeOffset now)
    {
        if (Channel == ApplicationChannel.Direct)
        {
            if (DraftRevision == 0) throw new DomainException("Заявка уже отправлена в банк");
            if (Status != ApplicationStatus.Draft || DraftRevision != revision) throw new StaleVersionException("Проверьте актуальную редакцию черновика");
        }
        else EnsureSeenByClient(revision);
        if (!consents.CoversSubmission)
            throw new DomainException("Для отправки заявки нужны согласия на запрос в БКИ, обработку ПДн и получение данных ФНС");
        Consents = consents;
        SubmittedAt = now;
        MoveTo(ApplicationStatus.Submitted, Client(actor), "Клиент проверил условия и дал согласия", now);
    }

    /// <summary>Клиент возвращает заявку агенту с комментарием, что исправить.</summary>
    public void ReturnToAgent(string? comment, int revision, string actor, DateTimeOffset now)
    {
        EnsureSeenByClient(revision);
        if (string.IsNullOrWhiteSpace(comment))
            throw new DomainException("Напишите агенту, что исправить");
        if (comment.Length > 400)
            throw new DomainException("Комментарий — до 400 символов");
        MoveTo(ApplicationStatus.Draft, Client(actor), $"Клиент вернул заявку: {comment.Trim()}", now);
    }

    /// <summary>Доступ агента закончился: его неподтверждённые заявки закрываются.</summary>
    public void CloseUnsent(string actor, string note, DateTimeOffset now)
    {
        if (!StatusTransitions.NotSent.Contains(Status))
            throw new DomainException("Заявка уже ушла в банк");
        MoveTo(ApplicationStatus.Cancelled, Client(actor), note, now);
    }

    /// <summary>Запись агента в журнал черновика: например, что предупреждения проверок он видел.</summary>
    public void NoteByAgent(AgentRef agent, string note, DateTimeOffset now)
    {
        EnsureOwnAgent(agent);
        Log(new ApplicationEvent(now, Status, Status, agent.Actor, note.Length > 500 ? note[..500] : note, ActorRole.Agent, agent.Id));
    }

    private void EnsureOwnAgent(AgentRef agent)
    {
        if (Channel != ApplicationChannel.Agent || AgentId != agent.Id)
            throw new DomainException("Заявку ведёт другой агент");
    }

    private void EnsureSeenByClient(int revision)
    {
        if (Channel != ApplicationChannel.Agent)
            throw new DomainException("Эту заявку подал сам клиент — подтверждать её не нужно");
        if (Status == ApplicationStatus.Draft || (Status == ApplicationStatus.AwaitingClient && revision != DraftRevision))
            throw new StaleVersionException("Агент изменил заявку после того, как вы её открыли. Обновите страницу и проверьте условия");
        if (Status != ApplicationStatus.AwaitingClient)
            throw new DomainException("Заявка уже не ждёт подтверждения");
    }

    private string ClientId => $"client:{CompanyInn}";
    private Author Client(string actor) => new(actor, ActorRole.Client, ClientId);
    private static Author System(string actor) => new(actor, ActorRole.System);

    // ---------- Шаги конвейера ----------

    public void StartValidation(DateTimeOffset now) => MoveTo(ApplicationStatus.Validation, System(PipelineActor), null, now);

    /// <summary>
    /// Проверка полноты: без данных об оборотах (не клиент РКО и нет выписки) просим документы.
    /// Профиль РКО, полученный на проверке, становится частью снимка — обогащение не запрашивает его ещё раз.
    /// </summary>
    public void CompleteValidation(AccountProfile account, DateTimeOffset now)
    {
        EnsureStatus(ApplicationStatus.Validation);
        if (!account.HasStatements && !HasBankStatement)
        {
            MoveTo(ApplicationStatus.NeedInfo, System(PipelineActor), "Нет данных об оборотах: компания не обслуживается в банке", now);
            return;
        }
        MoveTo(ApplicationStatus.Enrichment, System(PipelineActor), null, now);
        PartialSnapshot = (PartialSnapshot ?? PartialSnapshot.Empty) with { Account = account };
    }

    /// <summary>
    /// Часть источников недоступна: заявка остаётся на шаге и будет повторена, а не теряется.
    /// Полученные ответы сохраняются — повтор запросит только недостающие.
    /// </summary>
    public void RecordEnrichmentFailure(PartialSnapshot collected, IReadOnlyList<string> unavailable, DateTimeOffset now)
    {
        EnsureStatus(ApplicationStatus.Enrichment);
        PartialSnapshot = collected;
        EnrichmentAttempts++;
        UpdatedAt = now;
        if (EnrichmentAttempts == 1)
            Log(new ApplicationEvent(now, Status, Status, PipelineActor,
                $"{EnrichmentSources.NotResponding(unavailable, CompanyInn)} — повторяем запрос", ActorRole.System));
    }

    public void CompleteEnrichment(EnrichmentSnapshot snapshot, DateTimeOffset now)
    {
        EnsureStatus(ApplicationStatus.Enrichment);
        Snapshot = snapshot;
        PartialSnapshot = null;
        var note = EnrichmentAttempts > 0
            ? $"Данные получены после {EnrichmentAttempts} повторов"
            : $"{EnrichmentSources.NameFor(EnrichmentSources.Registry, CompanyInn)}, {EnrichmentSources.NameFor(EnrichmentSources.Statements, CompanyInn)}, "
              + $"{EnrichmentSources.RiskFlags}, {EnrichmentSources.Bureau}, обороты";
        MoveTo(ApplicationStatus.Scoring, System(PipelineActor), note, now);
    }

    public void ApplyAutomaticDecision(Decision decision, DateTimeOffset now)
    {
        EnsureStatus(ApplicationStatus.Scoring);
        Decision = WithValidity(decision, ToStatus(decision.Outcome), now, Tranches, Product, Amount);
        var note = decision.Outcome == Outcome.ManualReview
            ? "Нужен взгляд аналитика"
            : $"Балл {decision.Score}, PD {Text.Percent(decision.Pd)}, грейд {decision.RiskClass}";
        MoveTo(ToStatus(decision.Outcome), System(EngineActor), note, now);
    }

    /// <summary>
    /// Повторы шага исчерпаны. Заявка не висит молча: клиент видит понятную причину задержки,
    /// аналитик — заявку в списке «требуют внимания» с кнопкой «Повторить».
    /// </summary>
    public void MarkStalled(string reason, DateTimeOffset now)
    {
        if (!IsInPipeline)
            throw new DomainException($"Заявка в статусе {Status} не на автоматическом шаге");
        if (IsStalled) return;
        StalledAt = now;
        StallReason = reason;
        UpdatedAt = now;
        Log(new ApplicationEvent(now, Status, Status, PipelineActor, StallMessage, ActorRole.System));
    }

    /// <summary>Что видит клиент, пока заявка задержана.</summary>
    public string? StallMessage => IsStalled
        ? $"{(Status == ApplicationStatus.Signing ? "Выдача задерживается" : "Проверка задерживается")}: {StallReason}. Специалист банка уже видит заявку и продолжит её — ничего делать не нужно"
        : null;

    /// <summary>Аналитик перезапускает задержанный шаг: конвейер получит новый шаг для текущего статуса.</summary>
    public void ResumePipeline(string actor, DateTimeOffset now, string? login = null)
    {
        if (!IsStalled)
            throw new DomainException("Заявка не ждёт перезапуска: конвейер обрабатывает её сам");
        StalledAt = null;
        StallReason = null;
        UpdatedAt = now;
        Log(new ApplicationEvent(now, Status, Status, actor, "Проверка перезапущена", ActorRole.Underwriter, login));
        Raise(new PipelineResumed(Id, Status, now));
    }

    public void CompleteDisbursement(DateTimeOffset now) =>
        MoveTo(ApplicationStatus.Disbursed, System("АБС (симуляция)"), "Договор зарегистрирован, средства зачислены", now);

    // ---------- Действия клиента ----------

    public void AttachDocument(ApplicationDocument document, string actor, DateTimeOffset now) => AttachDocument(document, Client(actor), now);

    /// <summary>Документ загружает клиент или агент с доступом к клиенту — автор виден в журнале.</summary>
    public void AttachDocument(ApplicationDocument document, Author author, DateTimeOffset now)
    {
        var editableDraft = Status == ApplicationStatus.Draft && (author.Role == ActorRole.Agent && author.Id == AgentId ||
            author.Role == ActorRole.Client && Channel == ApplicationChannel.Direct);
        if (!editableDraft && Status is not (ApplicationStatus.NeedInfo or ApplicationStatus.ManualReview or ApplicationStatus.Submitted or ApplicationStatus.Validation))
            throw new DomainException("Документы можно загрузить, пока заявка на рассмотрении");
        if (_documents.Count >= 20)
            throw new DomainException("Слишком много документов в заявке");
        // Документы просил аналитик — заявка возвращается к нему; просила проверка полноты — снова на конвейер
        var backTo = InfoRequest is { ByAnalyst: true } ? ApplicationStatus.ManualReview : ApplicationStatus.Validation;
        _documents.Add(document);
        if (editableDraft) DraftRevision++;
        UpdatedAt = now;
        if (Status == ApplicationStatus.NeedInfo)
            MoveTo(backTo, author, $"Загружен документ: {document.FileName}", now);
        else
            Log(new ApplicationEvent(now, Status, Status, author.Name, $"Загружен документ: {document.FileName}", author.Role, author.Id));
    }

    /// <summary>Срок действия оферты: дальше поток и долги клиента могли измениться, условия считаются заново.</summary>
    public const int OfferValidDays = 30;

    public void AcceptOffer(string actor, DateTimeOffset now)
    {
        EnsureOfferValid(now);
        MoveTo(ApplicationStatus.OfferAccepted, Client(actor), null, now);
    }

    /// <summary>Принять и подписать можно только действующую оферту: за 30 дней поток и долги клиента могли измениться.</summary>
    private void EnsureOfferValid(DateTimeOffset now)
    {
        if (Decision?.Offer is not { } offer) throw new DomainException("По заявке нет оферты");
        if (offer.ValidUntil < now)
            throw new DomainException($"Условия устарели: оферта действовала до {offer.ValidUntil.Value.ToOffset(TimeSpan.FromHours(3)):dd.MM.yyyy}. Подайте заявку заново — условия рассчитаем по свежим данным");
    }

    /// <summary>Оферту, которую клиент может принять (одобрение или контроферта), ограничиваем сроком.</summary>
    private static Decision WithValidity(Decision decision, ApplicationStatus next, DateTimeOffset now, IReadOnlyList<PlannedTranche>? tranches, ProductCode product, decimal requested) =>
        next is ApplicationStatus.Approved or ApplicationStatus.CounterOffer && decision.Offer is { } offer
            ? decision with { Offer = offer with { ValidUntil = now.AddDays(OfferValidDays), Tranches = TranchePlan.Scaled(tranches, product, requested, offer.Amount, offer.TermMonths) } }
            : decision;

    public void Sign(string actor, DateTimeOffset now)
    {
        // Сначала статус (подпись не в том статусе — 409, как раньше), потом срок оферты
        StatusTransitions.EnsureAllowed(Status, ApplicationStatus.Signing);
        EnsureOfferValid(now);
        MoveTo(ApplicationStatus.Signing, Client(actor), "Оферта подписана (в целевом решении — с подтверждением)", now);
    }

    public void Cancel(string actor, DateTimeOffset now)
    {
        // Отзыв у аналитика снимает и решение, ждущее второй подписи: подтверждать больше нечего
        var note = Status switch
        {
            ApplicationStatus.ManualReview => "Клиент отозвал заявку до решения аналитика",
            ApplicationStatus.Draft or ApplicationStatus.AwaitingClient => "Клиент отклонил заявку, подготовленную агентом",
            _ => null,
        };
        MoveTo(ApplicationStatus.Cancelled, Client(actor), note, now);
        PendingDecision = null;
    }

    /// <summary>Оферта выдана, но не подписана, и её срок прошёл: она больше не обязательство банка и не держит продукт.</summary>
    public bool OfferExpired(DateTimeOffset now) =>
        Status is ApplicationStatus.Approved or ApplicationStatus.CounterOffer or ApplicationStatus.OfferAccepted
        && Decision?.Offer?.ValidUntil < now;

    /// <summary>Закрыть заявку с просроченной офертой: клиент сможет подать новую, условия посчитаем по свежим данным.</summary>
    public void Expire(DateTimeOffset now)
    {
        if (!OfferExpired(now)) throw new DomainException("Оферта ещё действует");
        MoveTo(ApplicationStatus.Cancelled, System("Банк"), $"Срок предложения истёк ({Decision!.Offer!.ValidUntil!.Value.ToOffset(TimeSpan.FromHours(3)):dd.MM.yyyy}) — заявка закрыта", now);
    }

    // ---------- Действия андеррайтера ----------

    /// <summary>Коридор ставки андеррайтера: от цены риска заёмщика (CreditPolicy.RateFor) до базы продукта + 8 п. п.</summary>
    public const decimal MaxRiskPremium = 0.08m;

    /// <summary>
    /// Одобрение или контроферта, после которых долг клиента в банке от этой суммы (сделка + текущие обязательства),
    /// — две подписи разных сотрудников (принцип четырёх глаз).
    /// </summary>
    public const decimal FourEyesThreshold = 50_000_000m;

    /// <param name="reassess">Пересчёт движком на условиях аналитика с текущими обязательствами клиента; без него — автооценка заявки.</param>
    /// <param name="ownDebt">Обязательства клиента в банке без этой заявки (одобренные, выданные, заявки в работе на другие продукты).</param>
    /// <param name="login">Логин сотрудника (NameIdentifier): вторую подпись сверяем по нему, имя в учётке может совпасть или смениться.</param>
    public void DecideManually(UnderwriterVerdict verdict, string underwriter, string? comment, DateTimeOffset now, UnderwriterTerms? terms = null,
        Func<LoanRequest, Decision>? reassess = null, decimal ownDebt = 0, string? login = null)
    {
        login ??= underwriter;
        EnsureStatus(ApplicationStatus.ManualReview);
        if (verdict == UnderwriterVerdict.ReturnForRework)
        {
            ReturnForRework(underwriter, login, comment, now);
            return;
        }
        // Клиент увидит этот текст в карточке заявки и в ленте: шаблон «нужны документы» не говорит, что загрузить
        if (comment?.Length > 500) throw new DomainException("Комментарий — до 500 символов");
        if (verdict == UnderwriterVerdict.Reject && string.IsNullOrWhiteSpace(comment)) throw new DomainException("Укажите причину отказа");
        if (verdict == UnderwriterVerdict.RequestInfo && string.IsNullOrWhiteSpace(comment))
            throw new DomainException("Напишите клиенту, какие документы нужны");
        // Сначала проверяем условия: на вторую подпись не должно уйти решение, которое политика не пропустит
        var (decision, next) = PlanManual(verdict, terms, reassess);
        // Вторая подпись — только для решений о деньгах: одобрение и контроферта. Запрос документов и отказ — одна подпись
        if (verdict is UnderwriterVerdict.Approve or UnderwriterVerdict.CounterOffer
            && decision.Offer is { } offer && ownDebt + offer.Amount >= FourEyesThreshold
            && !SecondSignature(verdict, new UnderwriterTerms(offer.Amount, offer.TermMonths, offer.Rate, verdict == UnderwriterVerdict.CounterOffer ? offer.Tranches ?? [] : Tranches), underwriter, login, comment, now))
            return;
        PendingDecision = null;
        Decision = verdict == UnderwriterVerdict.CounterOffer && decision.Offer is { } counter
            ? decision with { Offer = counter with { ValidUntil = now.AddDays(OfferValidDays) } }
            : WithValidity(decision, next, now, Tranches, Product, Amount);
        MoveTo(next, new Author(underwriter, ActorRole.Underwriter, login), comment, now);
    }

    /// <summary>
    /// Предпросмотр контроферты: платёж считает тот же код, что оферту, а не экран (J16, баг 1). Минимальная ставка видна
    /// до отправки (баг 10), а Problem — тот же отказ, который вернёт решение на этих условиях.
    /// </summary>
    public CounterOfferPreview PreviewCounterOffer(UnderwriterTerms terms, Func<LoanRequest, Decision>? reassess = null)
    {
        EnsureStatus(ApplicationStatus.ManualReview);
        var auto = Decision ?? throw new DomainException("Нет автоматической оценки для ручного решения");
        var product = ProductCatalog.Get(Product);
        var amount = terms.Amount ?? Amount;
        var term = terms.TermMonths ?? TermMonths;
        var maxRate = product.BaseRate + MaxRiskPremium;
        try
        {
            product.EnsureTermsAllowed(amount, term);
        }
        catch (DomainException e)
        {
            return new CounterOfferPreview(null, product.BaseRate, maxRate, auto.Limit, e.Message);
        }
        var request = Request with { Amount = amount, TermMonths = term };
        var assessed = reassess?.Invoke(request) ?? auto;
        var minRate = CreditPolicy.RateFor(product, assessed.Pd, request);
        var offer = DecisionEngine.MakeOffer(product, amount, term, terms.Rate ?? minRate);
        string? problem = null;
        try
        {
            offer = PlanManual(UnderwriterVerdict.CounterOffer, terms with { Amount = amount, TermMonths = term }, reassess).Decision.Offer!;
        }
        catch (DomainException e)
        {
            problem = e.Message;
        }
        return new CounterOfferPreview(offer, minRate, maxRate, assessed.Limit, problem);
    }

    /// <summary>Решение андеррайтера без изменения заявки: проверки политики и итоговые условия.</summary>
    private (Decision Decision, ApplicationStatus Next) PlanManual(UnderwriterVerdict verdict, UnderwriterTerms? terms, Func<LoanRequest, Decision>? reassess)
    {
        var auto = Decision ?? throw new DomainException("Нет автоматической оценки для ручного решения");
        var product = ProductCatalog.Get(Product);
        if (terms?.Rate is { } manual && manual > product.BaseRate + MaxRiskPremium)
            throw new DomainException($"Ставка по продукту «{product.Name}» — не выше {product.BaseRate + MaxRiskPremium:P1}");

        // Движок на условиях аналитика: DSCR и совокупный лимит — с обязательствами клиента на сейчас; ставка — не ниже цены риска
        decimal PolicyRate(decimal amount, int term, out Decision assessed)
        {
            var request = Request with { Amount = amount, TermMonths = term };
            assessed = reassess?.Invoke(request) ?? auto;
            if (assessed.StopFactors.Count > 0)
                throw new DomainException($"Не проходит по стоп-фактору: {assessed.StopFactors[0]}");
            if (amount > assessed.Limit)
                throw new DomainException(
                    $"Сумма {amount:N0} ₽ на {term} мес. выше лимита по политике ({assessed.Limit:N0} ₽; по DSCR — до {assessed.MaxAmountByDscr:N0} ₽, DSCR {assessed.Dscr:0.00} при пороге {CreditPolicy.MinDscr:0.00}): уменьшите сумму, увеличьте срок или передайте на кредитный комитет");
            var riskPrice = CreditPolicy.RateFor(product, assessed.Pd, request);
            if (terms?.Rate is { } underwriterRate && underwriterRate < riskPrice)
                throw new DomainException($"Ставка {underwriterRate:P2} ниже цены риска {riskPrice:P2} (база продукта и надбавка за ожидаемые потери при PD {assessed.Pd:P1})");
            return terms?.Rate ?? riskPrice;
        }

        switch (verdict)
        {
            case UnderwriterVerdict.Approve:
                // Одобрение — ровно на запрошенных сумме и сроке; другие условия оформляются контрофертой, чтобы клиент их увидел и принял
                if ((terms?.Amount is { } approveAmount && approveAmount != Amount) || (terms?.TermMonths is { } approveTerm && approveTerm != TermMonths))
                    throw new DomainException("Одобрение — на запрошенных сумме и сроке. Чтобы изменить условия, отправьте контроферту");
                if (terms?.Tranches is { } approvalPlan && !approvalPlan.SequenceEqual(Tranches ?? []))
                    throw new DomainException("Чтобы изменить план траншей, отправьте контроферту");
                var rate = PolicyRate(Amount, TermMonths, out var approved);
                return (auto with { Outcome = Outcome.Approved, Offer = DecisionEngine.MakeOffer(product, Amount, TermMonths, rate), Alternatives = null, LimitReason = null, OfferPd = approved.Pd, OfferDscr = approved.Dscr, DecidedBy = DecisionMaker.Underwriter, Advice = ["Аналитик одобрил заявку на запрошенных условиях. Примите их и подпишите — деньги придут на счёт."] }, ApplicationStatus.Approved);
            case UnderwriterVerdict.CounterOffer:
                // По умолчанию — 70% запроса в пределах лимита модели; андеррайтер может задать свои сумму, срок и ставку
                var amount = terms?.Amount ?? Math.Min(auto.Limit, Math.Floor(Amount * 0.7m / 100_000m) * 100_000m);
                var term = terms?.TermMonths ?? TermMonths;
                if (amount < product.MinAmount)
                    throw new DomainException($"Доступный лимит ниже минимальной суммы продукта ({product.MinAmount:N0} ₽): запросите документы или откажите");
                var counterPlan = terms?.Tranches is { } proposed
                    ? TranchePlan.Validated(Product, amount, term, proposed)
                    : TranchePlan.Scaled(Tranches, Product, Amount, amount, term);
                if (amount >= Amount && term == TermMonths && terms?.Rate is null && (counterPlan ?? []).SequenceEqual(Tranches ?? []))
                    throw new DomainException("Контроферта должна отличаться от запроса: меньше сумма, другой срок или ставка — иначе это одобрение");
                if (amount > Amount)
                    throw new DomainException($"Сумма контроферты не может быть больше запрошенной ({Amount:N0} ₽)");
                product.EnsureTermsAllowed(amount, term);
                var counterRate = PolicyRate(amount, term, out var countered);
                return (auto with { Outcome = Outcome.CounterOffer, Offer = DecisionEngine.MakeOffer(product, amount, term, counterRate) with { Tranches = counterPlan }, Alternatives = null, LimitReason = null, OfferPd = countered.Pd, OfferDscr = countered.Dscr, DecidedBy = DecisionMaker.Underwriter, Advice = [$"Аналитик предлагает {Text.RubShort(amount)} на {term} мес. Примите условия, если они подходят, или отмените заявку."] }, ApplicationStatus.CounterOffer);
            case UnderwriterVerdict.RequestInfo:
                return (auto, ApplicationStatus.NeedInfo);
            case UnderwriterVerdict.Reject:
                return (auto with { Outcome = Outcome.Rejected, Offer = null, Alternatives = null, LimitReason = null, OfferPd = null, OfferDscr = null, DecidedBy = DecisionMaker.Underwriter, Advice = ["Аналитик отказал по этой заявке. Причина — в истории заявки."] }, ApplicationStatus.Rejected);
            default:
                throw new DomainException($"Неизвестное решение {verdict}");
        }
    }

    /// <summary>
    /// Первая подпись крупного решения — запоминаем и ждём второго сотрудника. Вторая — только другой сотрудник
    /// и ровно на тех же условиях; другие условия — новое предложение, и снова нужна вторая подпись.
    /// Сравниваем итоговые условия оферты, а не ввод: «одобрить» без полей и с теми же полями явно — одно решение.
    /// </summary>
    private bool SecondSignature(UnderwriterVerdict verdict, UnderwriterTerms? terms, string underwriter, string login, string? comment, DateTimeOffset now)
    {
        var proposal = new PendingDecision(verdict, terms, comment, underwriter, now, login);
        if (PendingDecision is { } pending && pending.SameAs(proposal))
        {
            if (pending.SameAuthor(login))
                throw new DomainException("Вторую подпись ставит другой сотрудник: решение от 50 млн ₽ принимают двое");
            Log(new ApplicationEvent(now, Status, Status, underwriter, $"Вторая подпись: подтверждаю решение, предложенное {pending.ProposedBy}", ActorRole.Underwriter, login));
            return true;
        }
        PendingDecision = proposal;
        UpdatedAt = now;
        Log(new ApplicationEvent(now, Status, Status, underwriter, $"Предложено решение «{VerdictName(verdict)}» — нужна вторая подпись (от 50 млн ₽)", ActorRole.Underwriter, login));
        return false;
    }

    /// <summary>
    /// Вторая подпись не ставится: решение, ждущее подтверждения, снимается, заявка остаётся у аналитика.
    /// Возвращает другой сотрудник и обязательно с причиной — первый увидит её в журнале и примет новое решение.
    /// </summary>
    private void ReturnForRework(string underwriter, string login, string? comment, DateTimeOffset now)
    {
        if (PendingDecision is not { } pending)
            throw new DomainException("Нет решения, которое ждёт второй подписи");
        if (pending.SameAuthor(login))
            throw new DomainException("Вернуть на доработку может только второй аналитик");
        if (string.IsNullOrWhiteSpace(comment))
            throw new DomainException("Напишите, что доработать");
        PendingDecision = null;
        UpdatedAt = now;
        Log(new ApplicationEvent(now, Status, Status, underwriter, $"Вернул на доработку решение «{VerdictName(pending.Verdict)}», предложенное {pending.ProposedBy}: {comment}", ActorRole.Underwriter, login));
    }

    private static string VerdictName(UnderwriterVerdict verdict) => verdict switch
    {
        UnderwriterVerdict.Approve => "одобрить",
        UnderwriterVerdict.CounterOffer => "контроферта",
        UnderwriterVerdict.RequestInfo => "запросить документы",
        _ => "отказать",
    };

    public void RecordCollateralReview(CollateralFinding kind, string? evidence, string analyst, string login, DateTimeOffset now)
    {
        EnsureStatus(ApplicationStatus.ManualReview);
        if (PendingDecision is not null || IsStalled)
            throw new DomainException("Вернитесь к рассмотрению заявки, чтобы обновить сведения об обеспечении");
        if (!Enum.IsDefined(kind) || string.IsNullOrWhiteSpace(evidence) || evidence.Trim().Length > 400)
            throw new DomainException("Укажите результат проверки обеспечения и комментарий до 400 символов");
        var note = evidence.Trim();
        ApplicationReference.Check(this, note);
        if (CurrentCollateralReview() is { } previous && previous.CollateralFinding == kind && previous.Note == note)
            return;
        Log(new ApplicationEvent(now, Status, Status, analyst, note, ActorRole.Underwriter, login, kind));
        UpdatedAt = _history[^1].At;
    }

    public void ConfirmStatementReceipt(Guid documentId, string analyst, string login, DateTimeOffset now)
    {
        var file = _documents.SingleOrDefault(d => d.Id == documentId)
            ?? throw new DomainException("Файл не найден в этой заявке");
        if (file.Kind != DocumentKind.BankStatement) throw new DomainException("Выберите выписку по счёту");
        if (file.BankReceivedAt.HasValue) return;
        if (Status is not (ApplicationStatus.ManualReview or ApplicationStatus.NeedInfo))
            throw new DomainException("Получение выписки можно подтвердить на рассмотрении или при запросе документов");
        file.MarkReceived(analyst, now);
        Log(new ApplicationEvent(now, Status, Status, analyst, $"Подтверждено получение файла «{file.FileName}» ({file.Id})", ActorRole.Underwriter, login));
        UpdatedAt = _history[^1].At;
    }

    internal ApplicationEvent? LatestContactEvent() =>
        _history.Where(e => e.Contact is not null || e.ContactClosed == true || e.CollateralFinding.HasValue
            || (e.From != e.To && e.To is not (ApplicationStatus.Validation or ApplicationStatus.Enrichment or ApplicationStatus.Scoring))).MaxBy(e => e.At);

    public ApplicationEvent? CurrentContact() => LatestContactEvent() is { Contact: not null } last ? last : null;

    public void SetContact(AgentRef agent, ContactAgreement? agreement, DateTimeOffset expectedUpdate, DateTimeOffset now)
    {
        if (AgentId != agent.Id || Status is ApplicationStatus.Rejected or ApplicationStatus.Cancelled or ApplicationStatus.Disbursed)
            throw new DomainException("Договорённость доступна для своей незавершённой заявки");
        var contact = agreement?.Validated();
        if (contact is not null) ApplicationReference.Check(this, contact.Evidence);
        var previous = CurrentContact();
        if (contact == previous?.Contact) return;
        if (UpdatedAt.UtcTicks / 10 != expectedUpdate.UtcTicks / 10) throw new StaleVersionException("Карточка изменилась. Обновите её перед записью договорённости");
        var note = contact is null ? "Агент завершил ожидание ответа." : contact.Description();
        Log(new ApplicationEvent(now, Status, Status, agent.Name, note, ActorRole.Agent, agent.Id, Contact: contact, ContactClosed: contact is null));
        UpdatedAt = _history[^1].At;
    }

    public ApplicationEvent? CurrentCollateralReview()
    {
        if (Status != ApplicationStatus.ManualReview) return null;
        var latest = _history.Where(e => e.From != e.To || e.CollateralFinding.HasValue).MaxBy(e => e.At);
        return latest is { Role: ActorRole.Underwriter, CollateralFinding: not null } ? latest : null;
    }

    private void MoveTo(ApplicationStatus next, Author author, string? note, DateTimeOffset now)
    {
        StatusTransitions.EnsureAllowed(Status, next);
        var previous = Status;
        Status = next;
        UpdatedAt = now;
        StalledAt = null;
        StallReason = null;
        Log(new ApplicationEvent(now, previous, next, author.Name, note, author.Role, author.Id));
        Raise(new ApplicationStatusChanged(Id, previous, next, now));
    }

    /// <summary>
    /// Запись в журнал. Несколько событий одного действия (вторая подпись и одобрение) получают одно и то же «сейчас» —
    /// время чуть сдвигается, чтобы журнал читался в порядке событий и после загрузки из БД.
    /// </summary>
    private void Log(ApplicationEvent e)
    {
        var last = _history.Max(h => (DateTimeOffset?)h.At);
        _history.Add(last.HasValue && e.At <= last.Value ? e with { At = last.Value.AddTicks(10) } : e);
    }

    private void EnsureStatus(ApplicationStatus expected)
    {
        if (Status != expected)
            throw new DomainException($"Операция доступна в статусе {expected}, сейчас {Status}");
    }

    private static ApplicationStatus ToStatus(Outcome outcome) => outcome switch
    {
        Outcome.Approved => ApplicationStatus.Approved,
        Outcome.CounterOffer => ApplicationStatus.CounterOffer,
        Outcome.ManualReview => ApplicationStatus.ManualReview,
        _ => ApplicationStatus.Rejected,
    };
}

/// <summary>Предпросмотр контроферты. Offer пуст, если сумма или срок вне границ продукта; Problem — почему сервер не примет эти условия.</summary>
public sealed record CounterOfferPreview(Offer? Offer, decimal MinRate, decimal MaxRate, decimal Limit, string? Problem);

/// <summary>Условия, которые андеррайтер задаёт вручную; пустое поле — взять из автоматической оценки.</summary>
/// <param name="Tranches">Новый план траншей в контроферте; null — прежний с теми же долями.</param>
public sealed record UnderwriterTerms(decimal? Amount, int? TermMonths, decimal? Rate, IReadOnlyList<PlannedTranche>? Tranches = null);

/// <summary>
/// Решение, предложенное первым сотрудником и ожидающее второй подписи. ProposedBy — имя для журнала и карточки,
/// ProposedByLogin — логин, по нему сверяется вторая подпись (у решений до этого поля — null, сверка по имени).
/// </summary>
public sealed record PendingDecision(UnderwriterVerdict Verdict, UnderwriterTerms? Terms, string? Comment, string ProposedBy, DateTimeOffset At, string? ProposedByLogin = null)
{
    public bool SameAs(PendingDecision other) =>
        Verdict == other.Verdict && Equals(Terms is null ? null : Terms with { Tranches = null }, other.Terms is null ? null : other.Terms with { Tranches = null })
        && (Terms?.Tranches ?? []).SequenceEqual(other.Terms?.Tranches ?? []);

    public bool SameAuthor(string login) => (ProposedByLogin ?? ProposedBy) == login;
}

public enum UnderwriterVerdict
{
    Approve,
    CounterOffer,
    RequestInfo,
    Reject,

    /// <summary>Второй аналитик не подтверждает крупное решение и возвращает его первому с причиной.</summary>
    ReturnForRework,
}
