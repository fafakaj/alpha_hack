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

/// <summary>Метаданные документа. Содержимое хранится отдельно (хранилище документов), Sha256 — для сверки и аудита.</summary>
public sealed record ApplicationDocument(Guid Id, string FileName, string ContentType, long SizeBytes, DocumentKind Kind, DateTimeOffset UploadedAt, string? Sha256 = null);

public enum DocumentKind
{
    BankStatement,
    Other,
}

public sealed record ApplicationStatusChanged(Guid ApplicationId, ApplicationStatus? From, ApplicationStatus To, DateTimeOffset OccurredAt) : IDomainEvent;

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

    /// <summary>Оценочная стоимость залога, если он есть: от неё зависят лимит (LTV) и потери при дефолте (LGD).</summary>
    public decimal? CollateralValue { get; private set; }
    public ApplicationSource Source { get; private set; }
    public ConsentSet Consents { get; private set; }
    public ApplicationStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public int EnrichmentAttempts { get; private set; }

    /// <summary>Источники, которые уже ответили: повтор после сбоя запрашивает только недостающие (без повторного запроса в БКИ).</summary>
    public EnrichmentParts? PartialSnapshot { get; private set; }

    /// <summary>Профиль оборотов из разобранной выписки другого банка — по нему считается DSCR, если банк не видит счёт.</summary>
    public AccountProfile? StatementProfile { get; private set; }

    /// <summary>Конвейер не может продвинуть заявку (источник недоступен долго или шаг упал) — видно клиенту и в бэк-офисе.</summary>
    public string? PipelineIssue { get; private set; }

    public EnrichmentSnapshot? Snapshot { get; private set; }
    public Decision? Decision { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public uint Version { get; private set; }

    public IReadOnlyList<ApplicationEvent> History => _history;
    public IReadOnlyList<ApplicationDocument> Documents => _documents;

    public bool IsInPipeline => StatusTransitions.Automatic.Contains(Status);
    public bool HasBankStatement => StatementProfile is not null;
    public LoanRequest Request => new(Product, Amount, TermMonths, Collateral, Umbrella, CollateralValue);

    /// <summary>После стольких неудачных попыток обогащения заявка эскалируется: клиент и аналитик видят задержку.</summary>
    public const int EscalateAfterAttempts = 6;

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
        decimal? collateralValue = null)
    {
        var catalogProduct = ProductCatalog.Get(product);
        catalogProduct.EnsureTermsAllowed(amount, termMonths);
        if (!consents.CoversSubmission)
            throw new DomainException("Для отправки заявки нужны согласия на запрос в БКИ, обработку ПДн и получение данных ФНС");
        if (string.IsNullOrWhiteSpace(purpose) || purpose.Length > 200)
            throw new DomainException("Укажите цель кредита (до 200 символов)");
        if (catalogProduct.Collateral == CollateralPolicy.None && collateral)
            throw new DomainException($"Продукт «{catalogProduct.Name}» выдаётся без залога");
        var pledged = collateral || catalogProduct.Collateral == CollateralPolicy.Required;
        if (pledged && collateralValue is not > 0)
            throw new DomainException("Укажите оценочную стоимость залога: от неё зависит сумма кредита");
        if (collateralValue is > 1_000_000_000_000m)
            throw new DomainException("Слишком большая стоимость залога");

        var application = new LoanApplication
        {
            Id = Guid.CreateVersion7(now),
            CompanyInn = companyInn.Value,
            Product = product,
            Amount = amount,
            TermMonths = termMonths,
            Purpose = purpose.Trim(),
            Collateral = pledged,
            CollateralValue = pledged ? collateralValue : null,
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

    /// <summary>Проверка полноты: без данных об оборотах (не клиент РКО и нет разобранной выписки) просим документы.</summary>
    public void CompleteValidation(bool bankSeesTurnover, DateTimeOffset now)
    {
        EnsureStatus(ApplicationStatus.Validation);
        if (!bankSeesTurnover && !HasBankStatement)
            MoveTo(ApplicationStatus.NeedInfo, PipelineActor, "Нет данных об оборотах: компания не обслуживается в банке — нужна выписка в формате 1С или CSV", now);
        else
            MoveTo(ApplicationStatus.Enrichment, PipelineActor, null, now);
    }

    /// <summary>
    /// Источник недоступен: заявка остаётся на шаге и будет повторена, а не теряется. Ответы других источников
    /// сохраняются — повтор запросит только недостающие. После нескольких попыток — эскалация.
    /// </summary>
    public void RecordEnrichmentFailure(string source, EnrichmentParts? obtained, DateTimeOffset now)
    {
        EnsureStatus(ApplicationStatus.Enrichment);
        EnrichmentAttempts++;
        PartialSnapshot = obtained;
        UpdatedAt = now;
        if (EnrichmentAttempts == 1)
            _history.Add(new ApplicationEvent(now, Status, Status, PipelineActor, $"{source} не отвечает — повторяем запрос, ответы других источников сохранены"));
        if (EnrichmentAttempts == EscalateAfterAttempts)
        {
            PipelineIssue = $"{source} не отвечает дольше обычного";
            _history.Add(new ApplicationEvent(now, Status, Status, PipelineActor, $"Эскалация: {source} недоступен после {EscalateAfterAttempts} попыток — дежурный аналитик уведомлён, повторы продолжаются"));
        }
    }

    /// <summary>Шаг упал после всех повторов (dead letter): заявка не теряется, бэк-офис видит её в «Требуют внимания».</summary>
    public void MarkPipelineFailure(string reason, DateTimeOffset now)
    {
        if (!IsInPipeline) return;
        PipelineIssue = reason.Length > 300 ? reason[..300] : reason;
        UpdatedAt = now;
        _history.Add(new ApplicationEvent(now, Status, Status, PipelineActor, "Шаг конвейера не выполнился — заявку разбирает дежурный аналитик"));
    }

    /// <summary>Аналитик перезапускает застрявший шаг конвейера.</summary>
    public void RestartPipeline(string actor, DateTimeOffset now)
    {
        if (!IsInPipeline) throw new DomainException("Заявка не на автоматическом шаге конвейера");
        PipelineIssue = null;
        UpdatedAt = now;
        _history.Add(new ApplicationEvent(now, Status, Status, actor, "Шаг конвейера перезапущен"));
        Raise(new ApplicationStatusChanged(Id, Status, Status, now));
    }

    /// <summary>Данные для скоринга: снимок источников, а обороты — из разобранной выписки, если банк не видит счёт.</summary>
    public EnrichmentSnapshot WithStatement(EnrichmentSnapshot snapshot) =>
        StatementProfile is not null && !snapshot.Account.HasStatements ? snapshot with { Account = StatementProfile } : snapshot;

    public void CompleteEnrichment(EnrichmentSnapshot snapshot, DateTimeOffset now)
    {
        EnsureStatus(ApplicationStatus.Enrichment);
        Snapshot = WithStatement(snapshot);
        PartialSnapshot = null;
        PipelineIssue = null;
        var note = EnrichmentAttempts > 0
            ? $"Данные получены после {EnrichmentAttempts} повторов"
            : Snapshot.Account.Source == AccountDataSource.Statement
                ? "ЕГРЮЛ, ГИР БО, «Прозрачный бизнес», БКИ, реестр МСП; обороты — по выписке"
                : "ЕГРЮЛ, ГИР БО, «Прозрачный бизнес», БКИ, реестр МСП, обороты";
        MoveTo(ApplicationStatus.Scoring, PipelineActor, note, now);
    }

    public void ApplyAutomaticDecision(Decision decision, DateTimeOffset now)
    {
        EnsureStatus(ApplicationStatus.Scoring);
        Decision = decision;
        var note = decision.Outcome == Outcome.ManualReview
            ? "Нужен взгляд аналитика"
            : $"Балл {decision.Score}, PD {Text.Percent(decision.Pd)}, грейд {decision.RiskClass}";
        MoveTo(ToStatus(decision.Outcome), EngineActor, note, now);
    }

    public void CompleteDisbursement(DateTimeOffset now) =>
        MoveTo(ApplicationStatus.Disbursed, "АБС (симуляция)", "Договор зарегистрирован, средства зачислены", now);

    // ---------- Действия клиента ----------

    /// <param name="statement">Профиль оборотов, если документ — разобранная выписка.</param>
    public void AttachDocument(ApplicationDocument document, string actor, DateTimeOffset now, AccountProfile? statement = null)
    {
        if (Status is not (ApplicationStatus.NeedInfo or ApplicationStatus.ManualReview or ApplicationStatus.Submitted or ApplicationStatus.Validation))
            throw new DomainException("Документы можно загрузить, пока заявка на рассмотрении");
        if (_documents.Count >= 20)
            throw new DomainException("Слишком много документов в заявке");
        _documents.Add(document);
        if (statement is not null) StatementProfile = statement;
        UpdatedAt = now;
        // Запрос оборотов снимает только разобранная выписка; другой документ (PDF) просто сохраняется
        if (Status == ApplicationStatus.NeedInfo && (statement is not null || HasBankStatement || document.Kind == DocumentKind.Other && Decision is not null))
            MoveTo(ApplicationStatus.Validation, actor, $"Загружен документ: {document.FileName}", now);
        else
            _history.Add(new ApplicationEvent(now, Status, Status, actor, $"Загружен документ: {document.FileName}"));
    }

    public void AcceptOffer(string actor, DateTimeOffset now)
    {
        if (Decision?.Offer is null) throw new DomainException("По заявке нет оферты");
        MoveTo(ApplicationStatus.OfferAccepted, actor, null, now);
    }

    /// <summary>
    /// Отпечаток условий оферты: клиент подписывает именно эти сумму, срок и ставку. Если условия изменились после
    /// того, как клиент их увидел, подпись не пройдёт.
    /// </summary>
    public string OfferDigest()
    {
        var offer = Decision?.Offer ?? throw new DomainException("По заявке нет оферты");
        var text = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Id}|{Product}|{offer.Amount:0.00}|{offer.TermMonths}|{offer.Rate:0.0000}");
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16];
    }

    /// <summary>Подписание простой электронной подписью: клиент подтверждает отпечаток условий, которые видит на экране.</summary>
    public void Sign(string actor, string? confirmedDigest, DateTimeOffset now)
    {
        if (Status != ApplicationStatus.OfferAccepted) StatusTransitions.EnsureAllowed(Status, ApplicationStatus.Signing);
        if (string.IsNullOrWhiteSpace(confirmedDigest) || !string.Equals(confirmedDigest.Trim(), OfferDigest(), StringComparison.OrdinalIgnoreCase))
            throw new DomainException("Условия оферты изменились или не подтверждены — обновите страницу и проверьте условия перед подписью");
        MoveTo(ApplicationStatus.Signing, actor, $"Оферта подписана ПЭП, отпечаток условий {OfferDigest()}", now);
    }

    public void Cancel(string actor, DateTimeOffset now) => MoveTo(ApplicationStatus.Cancelled, actor, null, now);

    // ---------- Действия андеррайтера ----------

    /// <summary>Коридор ставки андеррайтера: от скидки за поручительство до максимальной надбавки за риск.</summary>
    public const decimal MaxRateDiscount = 0.02m, MaxRiskPremium = 0.08m;

    public void DecideManually(UnderwriterVerdict verdict, string underwriter, string? comment, DateTimeOffset now, UnderwriterTerms? terms = null)
    {
        EnsureStatus(ApplicationStatus.ManualReview);
        var auto = Decision ?? throw new DomainException("Нет автоматической оценки для ручного решения");
        var product = ProductCatalog.Get(Product);
        var rate = terms?.Rate ?? auto.Offer?.Rate ?? CreditPolicy.RateFor(product, auto.RiskClass, Request);
        if (terms?.Rate is { } manual && (manual < product.BaseRate - MaxRateDiscount || manual > product.BaseRate + MaxRiskPremium))
            throw new DomainException($"Ставка по продукту «{product.Name}» — от {product.BaseRate - MaxRateDiscount:P1} до {product.BaseRate + MaxRiskPremium:P1}");
        switch (verdict)
        {
            case UnderwriterVerdict.Approve:
                // Одобрение — ровно на запрошенных сумме и сроке; другие условия оформляются контрофертой, чтобы клиент их увидел и принял
                if ((terms?.Amount is { } approveAmount && approveAmount != Amount) || (terms?.TermMonths is { } approveTerm && approveTerm != TermMonths))
                    throw new DomainException("Одобрение — на запрошенных сумме и сроке. Чтобы изменить условия, отправьте контроферту");
                if (Amount > auto.Limit)
                    throw new DomainException($"Сумма {Amount:N0} ₽ выше лимита по политике ({auto.Limit:N0} ₽): нужна контроферта или решение кредитного комитета");
                Decision = auto with
                {
                    Outcome = Outcome.Approved,
                    Offer = DecisionEngine.MakeOffer(product, Amount, TermMonths, rate),
                    Alternatives = null,
                    DecidedBy = DecisionMaker.Underwriter,
                    Advice = ["Кредитный аналитик одобрил заявку на запрошенных условиях. Проверьте оферту и подпишите её в кабинете."],
                };
                MoveTo(ApplicationStatus.Approved, underwriter, comment, now);
                break;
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
                if (amount > auto.Limit && auto.Limit > 0)
                    throw new DomainException($"Сумма контроферты выше лимита по политике ({auto.Limit:N0} ₽): нужно решение кредитного комитета");
                product.EnsureTermsAllowed(amount, term);
                Decision = auto with
                {
                    Outcome = Outcome.CounterOffer,
                    Offer = DecisionEngine.MakeOffer(product, amount, term, rate),
                    Alternatives = null,
                    DecidedBy = DecisionMaker.Underwriter,
                    Advice = [$"Кредитный аналитик предлагает {amount:N0} ₽ на {term} мес. под {rate:P1}. Если условия подходят — примите их, если нет — откажитесь, это бесплатно."],
                };
                MoveTo(ApplicationStatus.CounterOffer, underwriter, comment, now);
                break;
            case UnderwriterVerdict.RequestInfo:
                Decision = auto with { Advice = [$"Аналитику нужны документы: {comment ?? "дополнительные сведения о бизнесе"}. Загрузите их в карточке заявки."] };
                MoveTo(ApplicationStatus.NeedInfo, underwriter, comment ?? "Нужны дополнительные документы", now);
                break;
            case UnderwriterVerdict.Reject:
                Decision = auto with
                {
                    Outcome = Outcome.Rejected,
                    Offer = null,
                    Alternatives = null,
                    DecidedBy = DecisionMaker.Underwriter,
                    Advice = [comment is null ? "Кредитный аналитик не одобрил заявку. Причины — в паспорте решения." : $"Кредитный аналитик не одобрил заявку: {comment}", .. auto.Advice.Where(a => !a.StartsWith("Заявку смотрит", StringComparison.Ordinal))],
                };
                MoveTo(ApplicationStatus.Rejected, underwriter, comment, now);
                break;
            default:
                throw new DomainException($"Неизвестное решение {verdict}");
        }
    }

    private void MoveTo(ApplicationStatus next, string actor, string? note, DateTimeOffset now)
    {
        StatusTransitions.EnsureAllowed(Status, next);
        var previous = Status;
        Status = next;
        UpdatedAt = now;
        _history.Add(new ApplicationEvent(now, previous, next, actor, note));
        Raise(new ApplicationStatusChanged(Id, previous, next, now));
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

/// <summary>Условия, которые андеррайтер задаёт вручную; пустое поле — взять из автоматической оценки.</summary>
public sealed record UnderwriterTerms(decimal? Amount, int? TermMonths, decimal? Rate);

public enum UnderwriterVerdict
{
    Approve,
    CounterOffer,
    RequestInfo,
    Reject,
}
