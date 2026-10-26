using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Domain.Applications;

public enum ApplicationSource
{
    Manual,
    Radar,
    Simulator,
}

/// <summary>Согласия клиента. Без согласия на БКИ и ПДн заявку не отправить.</summary>
public sealed record ConsentSet(bool CreditBureau, bool PersonalData, bool TaxData)
{
    public bool CoversSubmission => CreditBureau && PersonalData && TaxData;
}

public sealed record ApplicationEvent(DateTimeOffset At, ApplicationStatus? From, ApplicationStatus To, string Actor, string? Note);

/// <summary>Statement — итоги разобранной выписки (только у выписки 1С/CSV); сам файл лежит в хранилище документов.</summary>
public sealed record ApplicationDocument(Guid Id, string FileName, string ContentType, long SizeBytes, DocumentKind Kind, DateTimeOffset UploadedAt, StatementSummary? Statement = null);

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
    public ConsentSet Consents { get; private set; }
    public ApplicationStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public int EnrichmentAttempts { get; private set; }
    public EnrichmentSnapshot? Snapshot { get; private set; }

    /// <summary>Ответы источников, полученные до сбоя одного из них. После успешного обогащения — пусто, всё в <see cref="Snapshot"/>.</summary>
    public PartialSnapshot? PartialSnapshot { get; private set; }
    public Decision? Decision { get; private set; }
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
    public uint Version { get; private set; }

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
        Pledge? pledge = null)
    {
        var catalogProduct = ProductCatalog.Get(product);
        catalogProduct.EnsureTermsAllowed(amount, termMonths);
        if (!consents.CoversSubmission)
            throw new DomainException("Для отправки заявки нужны согласия на запрос в БКИ, обработку ПДн и получение данных ФНС");
        if (string.IsNullOrWhiteSpace(purpose) || purpose.Length > 200)
            throw new DomainException("Укажите цель кредита (до 200 символов)");
        catalogProduct.EnsureCollateralAllowed(collateral, pledge);
        var withCollateral = collateral || catalogProduct.Collateral == CollateralPolicy.Required;

        var application = new LoanApplication
        {
            Id = Guid.CreateVersion7(now),
            CompanyInn = companyInn.Value,
            Product = product,
            Amount = amount,
            TermMonths = termMonths,
            Purpose = purpose.Trim(),
            Collateral = withCollateral,
            CollateralType = withCollateral ? pledge!.Type : null,
            CollateralValue = withCollateral ? pledge!.Value : null,
            Umbrella = umbrella,
            Source = source,
            Consents = consents,
            Status = ApplicationStatus.Submitted,
            CreatedAt = now,
            UpdatedAt = now,
            IdempotencyKey = idempotencyKey,
        };
        var note = source == ApplicationSource.Radar ? "Из карточки радара в ленте" : null;
        application._history.Add(new ApplicationEvent(now, null, ApplicationStatus.Submitted, actor, note));
        application.Raise(new ApplicationStatusChanged(application.Id, null, ApplicationStatus.Submitted, now));
        return application;
    }

    // ---------- Шаги конвейера ----------

    public void StartValidation(DateTimeOffset now) => MoveTo(ApplicationStatus.Validation, PipelineActor, null, now);

    /// <summary>
    /// Проверка полноты: без данных об оборотах (не клиент РКО и нет выписки) просим документы.
    /// Профиль РКО, полученный на проверке, становится частью снимка — обогащение не запрашивает его ещё раз.
    /// </summary>
    public void CompleteValidation(AccountProfile account, DateTimeOffset now)
    {
        EnsureStatus(ApplicationStatus.Validation);
        if (!account.HasStatements && !HasBankStatement)
        {
            MoveTo(ApplicationStatus.NeedInfo, PipelineActor, "Нет данных об оборотах: компания не обслуживается в банке", now);
            return;
        }
        MoveTo(ApplicationStatus.Enrichment, PipelineActor, null, now);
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
                $"{EnrichmentSources.NotResponding(unavailable, CompanyInn)} — повторяем запрос"));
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
        MoveTo(ApplicationStatus.Scoring, PipelineActor, note, now);
    }

    public void ApplyAutomaticDecision(Decision decision, DateTimeOffset now)
    {
        EnsureStatus(ApplicationStatus.Scoring);
        Decision = WithValidity(decision, ToStatus(decision.Outcome), now);
        var note = decision.Outcome == Outcome.ManualReview
            ? "Нужен взгляд аналитика"
            : $"Балл {decision.Score}, PD {Text.Percent(decision.Pd)}, грейд {decision.RiskClass}";
        MoveTo(ToStatus(decision.Outcome), EngineActor, note, now);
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
        Log(new ApplicationEvent(now, Status, Status, PipelineActor, StallMessage));
    }

    /// <summary>Что видит клиент, пока заявка задержана.</summary>
    public string? StallMessage => IsStalled
        ? $"{(Status == ApplicationStatus.Signing ? "Выдача задерживается" : "Проверка задерживается")}: {StallReason}. Специалист банка уже видит заявку и продолжит её — ничего делать не нужно"
        : null;

    /// <summary>Аналитик перезапускает задержанный шаг: конвейер получит новый шаг для текущего статуса.</summary>
    public void ResumePipeline(string actor, DateTimeOffset now)
    {
        if (!IsStalled)
            throw new DomainException("Заявка не ждёт перезапуска: конвейер обрабатывает её сам");
        StalledAt = null;
        StallReason = null;
        UpdatedAt = now;
        Log(new ApplicationEvent(now, Status, Status, actor, "Проверка перезапущена"));
        Raise(new PipelineResumed(Id, Status, now));
    }

    public void CompleteDisbursement(DateTimeOffset now) =>
        MoveTo(ApplicationStatus.Disbursed, "АБС (симуляция)", "Договор зарегистрирован, средства зачислены", now);

    // ---------- Действия клиента ----------

    public void AttachDocument(ApplicationDocument document, string actor, DateTimeOffset now)
    {
        if (Status is not (ApplicationStatus.NeedInfo or ApplicationStatus.ManualReview or ApplicationStatus.Submitted or ApplicationStatus.Validation))
            throw new DomainException("Документы можно загрузить, пока заявка на рассмотрении");
        if (_documents.Count >= 20)
            throw new DomainException("Слишком много документов в заявке");
        // Документы просил аналитик — заявка возвращается к нему; просила проверка полноты — снова на конвейер
        var backTo = InfoRequest is { ByAnalyst: true } ? ApplicationStatus.ManualReview : ApplicationStatus.Validation;
        _documents.Add(document);
        UpdatedAt = now;
        if (Status == ApplicationStatus.NeedInfo)
            MoveTo(backTo, actor, $"Загружен документ: {document.FileName}", now);
        else
            Log(new ApplicationEvent(now, Status, Status, actor, $"Загружен документ: {document.FileName}"));
    }

    /// <summary>Срок действия оферты: дальше поток и долги клиента могли измениться, условия считаются заново.</summary>
    public const int OfferValidDays = 30;

    public void AcceptOffer(string actor, DateTimeOffset now)
    {
        EnsureOfferValid(now);
        MoveTo(ApplicationStatus.OfferAccepted, actor, null, now);
    }

    /// <summary>Принять и подписать можно только действующую оферту: за 30 дней поток и долги клиента могли измениться.</summary>
    private void EnsureOfferValid(DateTimeOffset now)
    {
        if (Decision?.Offer is not { } offer) throw new DomainException("По заявке нет оферты");
        if (offer.ValidUntil < now)
            throw new DomainException($"Условия устарели: оферта действовала до {offer.ValidUntil.Value.ToOffset(TimeSpan.FromHours(3)):dd.MM.yyyy}. Подайте заявку заново — условия рассчитаем по свежим данным");
    }

    /// <summary>Оферту, которую клиент может принять (одобрение или контроферта), ограничиваем сроком.</summary>
    private static Decision WithValidity(Decision decision, ApplicationStatus next, DateTimeOffset now) =>
        next is ApplicationStatus.Approved or ApplicationStatus.CounterOffer && decision.Offer is { } offer
            ? decision with { Offer = offer with { ValidUntil = now.AddDays(OfferValidDays) } }
            : decision;

    public void Sign(string actor, DateTimeOffset now)
    {
        // Сначала статус (подпись не в том статусе — 409, как раньше), потом срок оферты
        StatusTransitions.EnsureAllowed(Status, ApplicationStatus.Signing);
        EnsureOfferValid(now);
        MoveTo(ApplicationStatus.Signing, actor, "Оферта подписана (в целевом решении — с подтверждением)", now);
    }

    public void Cancel(string actor, DateTimeOffset now)
    {
        // Отзыв у аналитика снимает и решение, ждущее второй подписи: подтверждать больше нечего
        var withdrawn = Status == ApplicationStatus.ManualReview;
        MoveTo(ApplicationStatus.Cancelled, actor, withdrawn ? "Клиент отозвал заявку до решения аналитика" : null, now);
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
        MoveTo(ApplicationStatus.Cancelled, "Банк", $"Срок предложения истёк ({Decision!.Offer!.ValidUntil!.Value.ToOffset(TimeSpan.FromHours(3)):dd.MM.yyyy}) — заявка закрыта", now);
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
        if (verdict == UnderwriterVerdict.RequestInfo && string.IsNullOrWhiteSpace(comment))
            throw new DomainException("Напишите клиенту, какие документы нужны");
        // Сначала проверяем условия: на вторую подпись не должно уйти решение, которое политика не пропустит
        var (decision, next) = PlanManual(verdict, terms, reassess);
        // Вторая подпись — только для решений о деньгах: одобрение и контроферта. Запрос документов и отказ — одна подпись
        if (verdict is UnderwriterVerdict.Approve or UnderwriterVerdict.CounterOffer
            && decision.Offer is { } offer && ownDebt + offer.Amount >= FourEyesThreshold
            && !SecondSignature(verdict, new UnderwriterTerms(offer.Amount, offer.TermMonths, offer.Rate), underwriter, login, comment, now))
            return;
        PendingDecision = null;
        Decision = WithValidity(decision, next, now);
        MoveTo(next, underwriter, comment, now);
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
                var rate = PolicyRate(Amount, TermMonths, out _);
                return (auto with { Outcome = Outcome.Approved, Offer = DecisionEngine.MakeOffer(product, Amount, TermMonths, rate), Alternatives = null, DecidedBy = DecisionMaker.Underwriter, Advice = ["Аналитик одобрил заявку на запрошенных условиях. Примите их и подпишите — деньги придут на счёт."] }, ApplicationStatus.Approved);
            case UnderwriterVerdict.CounterOffer:
                // По умолчанию — 70% запроса в пределах лимита модели; андеррайтер может задать свои сумму, срок и ставку
                var amount = terms?.Amount ?? Math.Min(auto.Limit, Math.Floor(Amount * 0.7m / 100_000m) * 100_000m);
                var term = terms?.TermMonths ?? TermMonths;
                if (amount < product.MinAmount)
                    throw new DomainException($"Доступный лимит ниже минимальной суммы продукта ({product.MinAmount:N0} ₽): запросите документы или откажите");
                if (amount >= Amount && term == TermMonths && terms?.Rate is null)
                    throw new DomainException("Контроферта должна отличаться от запроса: меньше сумма, другой срок или ставка — иначе это одобрение");
                if (amount > Amount)
                    throw new DomainException($"Сумма контроферты не может быть больше запрошенной ({Amount:N0} ₽)");
                product.EnsureTermsAllowed(amount, term);
                var counterRate = PolicyRate(amount, term, out _);
                return (auto with { Outcome = Outcome.CounterOffer, Offer = DecisionEngine.MakeOffer(product, amount, term, counterRate), Alternatives = null, DecidedBy = DecisionMaker.Underwriter, Advice = [$"Аналитик предлагает {Text.RubShort(amount)} на {term} мес. Примите условия, если они подходят, или отмените заявку."] }, ApplicationStatus.CounterOffer);
            case UnderwriterVerdict.RequestInfo:
                return (auto, ApplicationStatus.NeedInfo);
            case UnderwriterVerdict.Reject:
                return (auto with { Outcome = Outcome.Rejected, Offer = null, Alternatives = null, DecidedBy = DecisionMaker.Underwriter, Advice = ["Аналитик отказал по этой заявке. Причина — в истории заявки."] }, ApplicationStatus.Rejected);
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
            Log(new ApplicationEvent(now, Status, Status, underwriter, $"Вторая подпись: подтверждаю решение, предложенное {pending.ProposedBy}"));
            return true;
        }
        PendingDecision = proposal;
        UpdatedAt = now;
        Log(new ApplicationEvent(now, Status, Status, underwriter, $"Предложено решение «{VerdictName(verdict)}» — нужна вторая подпись (от 50 млн ₽)"));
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
        Log(new ApplicationEvent(now, Status, Status, underwriter, $"Вернул на доработку решение «{VerdictName(pending.Verdict)}», предложенное {pending.ProposedBy}: {comment}"));
    }

    private static string VerdictName(UnderwriterVerdict verdict) => verdict switch
    {
        UnderwriterVerdict.Approve => "одобрить",
        UnderwriterVerdict.CounterOffer => "контроферта",
        UnderwriterVerdict.RequestInfo => "запросить документы",
        _ => "отказать",
    };

    private void MoveTo(ApplicationStatus next, string actor, string? note, DateTimeOffset now)
    {
        StatusTransitions.EnsureAllowed(Status, next);
        var previous = Status;
        Status = next;
        UpdatedAt = now;
        StalledAt = null;
        StallReason = null;
        Log(new ApplicationEvent(now, previous, next, actor, note));
        Raise(new ApplicationStatusChanged(Id, previous, next, now));
    }

    /// <summary>
    /// Запись в журнал. Несколько событий одного действия (вторая подпись и одобрение) получают одно и то же «сейчас» —
    /// время чуть сдвигается, чтобы журнал читался в порядке событий и после загрузки из БД.
    /// </summary>
    private void Log(ApplicationEvent e) =>
        _history.Add(_history.Count > 0 && e.At <= _history[^1].At ? e with { At = _history[^1].At.AddTicks(10) } : e);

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

/// <summary>Условия, которые андеррайтер задаёт вручную; пустое поле — взять из автоматической оценки.</summary>
public sealed record UnderwriterTerms(decimal? Amount, int? TermMonths, decimal? Rate);

/// <summary>
/// Решение, предложенное первым сотрудником и ожидающее второй подписи. ProposedBy — имя для журнала и карточки,
/// ProposedByLogin — логин, по нему сверяется вторая подпись (у решений до этого поля — null, сверка по имени).
/// </summary>
public sealed record PendingDecision(UnderwriterVerdict Verdict, UnderwriterTerms? Terms, string? Comment, string ProposedBy, DateTimeOffset At, string? ProposedByLogin = null)
{
    public bool SameAs(PendingDecision other) => Verdict == other.Verdict && Equals(Terms, other.Terms);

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
