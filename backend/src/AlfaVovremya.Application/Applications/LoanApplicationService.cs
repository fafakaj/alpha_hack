using AlfaVovremya.Application.Lending;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Application.Applications;

public sealed record SubmitApplicationCommand(
    ProductCode Product,
    decimal Amount,
    int TermMonths,
    string Purpose,
    bool Collateral,
    bool Umbrella,
    ConsentSet Consents,
    ApplicationSource Source,
    Pledge? Pledge = null,
    IReadOnlyList<PlannedTranche>? Tranches = null,
    TrancheAdviceRecord? TrancheAdvice = null,
    Guid? OfferId = null);

/// <summary>Долг клиента: в других банках (БКИ), в нашем банке (выдачи и заявки в работе) и по этой заявке.</summary>
public sealed record ClientDebt(decimal Bureau, decimal Bank, decimal Requested)
{
    public decimal Total => Bureau + Bank + Requested;
}

public sealed record UploadedFile(string FileName, string ContentType, long Length, Func<Stream> OpenRead, DocumentKind? DeclaredKind = null)
{
    public UploadedFile(string fileName, string contentType, byte[] content, DocumentKind? declaredKind = null)
        : this(fileName, contentType, content.LongLength, () => new MemoryStream(content, writable: false), declaredKind) { }
}

/// <summary>Сценарии клиента и андеррайтера над заявкой. Бизнес-правила — в агрегате, здесь оркестрация.</summary>
public sealed class LoanApplicationService(
    ILoanApplicationRepository repository,
    IBorrowerDataGateway gateway,
    DocumentPolicy documentPolicy,
    TimeProvider clock,
    IDocumentStore? documentStore = null,
    DecisionEngine? engine = null,
    ILoanRepository? loans = null,
    Offers.OfferService? offers = null,
    Agents.IDraftCheckStore? draftChecks = null)
{
    private readonly StatementParser _statementParser = new();
    private readonly DecisionEngine _engine = engine ?? new DecisionEngine();

    public async Task<LoanApplication> SubmitAsync(string inn, SubmitApplicationCommand command, string actor, string? idempotencyKey, CancellationToken ct) =>
        (await SubmitOrReplayAsync(inn, command, actor, idempotencyKey, ct)).Application;

    /// <summary>Подать заявку. Replayed — повтор с тем же Idempotency-Key: заявка уже была, новая не создана (HTTP 200, а не 201).</summary>
    public async Task<(LoanApplication Application, bool Replayed)> SubmitOrReplayAsync(
        string inn, SubmitApplicationCommand command, string actor, string? idempotencyKey, CancellationToken ct)
    {
        var companyInn = new Inn(inn);
        // Деньги — до копейки, как в БД (numeric(18,2)): иначе повтор с тем же Idempotency-Key не совпал бы с сохранённой заявкой
        ProductCatalog.Get(command.Product).EnsureTermsAllowed(command.Amount, command.TermMonths);
        if (idempotencyKey is not null)
        {
            // Повторная отправка с тем же ключом (двойной клик, ретрай сети) не создаёт дубль
            var existing = await repository.FindByIdempotencyKeyAsync(companyInn.Value, idempotencyKey, ct);
            if (existing is not null) return (SameRequest(existing, command), true);
        }

        _ = await gateway.FindRegistrationAsync(companyInn.Value, ct)
            ?? throw new NotFoundException($"Компания с ИНН {companyInn} не найдена в реестре");

        var company = await CloseExpiredOffersAsync(companyInn.Value, ct);
        if (OwnExposures.Duplicate(company, command.Product, await LoansAsync(companyInn.Value, ct)) is { } duplicate)
        {
            // Параллельный запрос с тем же ключом успел сохраниться между двумя проверками: это та же заявка, а не дубль
            if (idempotencyKey is not null && duplicate.IdempotencyKey == idempotencyKey) return (SameRequest(duplicate, command), true);
            throw DuplicateError(duplicate);
        }

        var offer = command.OfferId is { } offerId && offers is not null ? await offers.ForApplicationAsync(companyInn.Value, offerId, command.Product, ct) : null;
        var application = LoanApplication.Submit(
            companyInn,
            command.Product,
            command.Amount,
            command.TermMonths,
            command.Purpose,
            command.Collateral,
            command.Umbrella,
            command.Consents,
            offer is null ? command.Source == ApplicationSource.BankOffer ? ApplicationSource.Manual : command.Source : ApplicationSource.BankOffer,
            actor,
            idempotencyKey,
            clock.GetUtcNow(),
            command.Pledge,
            command.Tranches, offer?.Id);
        if (command.TrancheAdvice is { } advice) application.RecordTrancheAdvice(advice, new Author(actor, ActorRole.Client, "client:" + companyInn.Value), clock.GetUtcNow());
        offer?.Apply(application.Id, clock.GetUtcNow());
        repository.Add(application);
        try
        {
            await repository.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is DuplicateRequestException or OpenApplicationExistsException)
        {
            // Двойной клик: два запроса пришли одновременно, и БД пропустила только первый.
            // Тот же ключ — отдаём ту же заявку, без ключа — объясняем, какая заявка уже открыта
            if (idempotencyKey is not null && await repository.FindByIdempotencyKeyAsync(companyInn.Value, idempotencyKey, ct) is { } same)
                return (SameRequest(same, command), true);
            if (OwnExposures.Duplicate(await repository.ListByCompanyAsync(companyInn.Value, ct), command.Product, await LoansAsync(companyInn.Value, ct)) is { } saved)
                throw DuplicateError(saved);
            throw new DomainException("Повторите запрос");
        }
        return (application, false);
    }

    /// <summary>Просроченные неподписанные оферты закрываем: иначе они вечно держали бы продукт («уже есть заявка»).</summary>
    private async Task<IReadOnlyList<LoanApplication>> CloseExpiredOffersAsync(string inn, CancellationToken ct)
    {
        var company = await repository.ListByCompanyAsync(inn, ct);
        var now = clock.GetUtcNow();
        var expired = company.Where(a => a.OfferExpired(now)).ToList();
        foreach (var stale in expired) stale.Expire(now);
        if (expired.Count > 0) await repository.SaveChangesAsync(ct);
        return company;
    }

    /// <summary>
    /// Клиент подтверждает заявку агента: ту редакцию, которую видел, со своими согласиями. Дубль по продукту проверяется здесь,
    /// а не при создании черновика. Повторное подтверждение той же редакции (двойной клик) возвращает ту же заявку.
    /// </summary>
    /// <param name="aiAgent">Черновик собирает ИИ-ассистент банка (AiAgent.AiCreditAgent): только он ставит источник AiAgent и обещает возврат.</param>
    public async Task<LoanApplication> SaveClientDraftAsync(string inn, Guid id, int revision, DraftTerms terms, ApplicationSource source, string actor, CancellationToken ct,
        (bool By, decimal? CashbackRate) aiAgent = default)
    {
        if (source == ApplicationSource.AiAgent && !aiAgent.By) source = ApplicationSource.Manual;
        var company = new Inn(inn);
        if (id == Guid.Empty || revision < 0) throw new DomainException("Проверьте идентификатор и редакцию черновика");
        var draft = await repository.FindAsync(id, ct);
        if (draft is not null && (draft.Channel != ApplicationChannel.Direct || draft.CompanyInn != company.Value))
            throw new NotFoundException("Черновик не найден");
        if (terms.OfferId is { } offerId)
        {
            if (offers is null) throw new DomainException("Предложения временно недоступны");
            await offers.ForApplicationAsync(company.Value, offerId, terms.Product, ct);
        }
        if (draft is null)
        {
            if (revision != 0) throw new StaleVersionException("Черновик больше недоступен");
            draft = LoanApplication.CreateClientDraft(company, id, terms, terms.OfferId.HasValue ? ApplicationSource.BankOffer :
                source == ApplicationSource.BankOffer ? ApplicationSource.Manual : source, actor, clock.GetUtcNow());
            repository.Add(draft);
        }
        else draft.EditClientDraft(revision, terms, actor, clock.GetUtcNow());
        if (aiAgent.CashbackRate is { } rate && draft.Source == ApplicationSource.AiAgent) draft.PromiseCashback(rate);
        await repository.SaveChangesAsync(ct);
        return draft;
    }

    public async Task<LoanApplication> ConfirmDraftAsync(string inn, Guid id, ConsentSet consents, int revision, string actor, CancellationToken ct,
        bool acknowledgeWarnings = false, string? checkToken = null)
    {
        var application = await GetOwnedAsync(inn, id, ct);
        if (application.SubmittedAt is not null && application.DraftRevision > 0 && application.DraftRevision == revision) return application;
        var company = await CloseExpiredOffersAsync(application.CompanyInn, ct);
        if (OwnExposures.Duplicate(company.Where(a => a.Id != id), application.Product, await LoansAsync(application.CompanyInn, ct)) is { } duplicate) throw DuplicateError(duplicate);
        if (application.Channel == ApplicationChannel.Direct)
        {
            if (application.Status != ApplicationStatus.Draft || application.DraftRevision != revision) throw new StaleVersionException("Проверьте актуальную редакцию");
            var result = await (draftChecks ?? throw new InvalidOperationException("Не настроены проверки черновика")).PrepareSendAsync(application, ct);
            if (checkToken != result.Token) throw new StaleVersionException("Проверьте обновлённые результаты");
            Agents.DraftCheckPolicy.Validate(result, acknowledgeWarnings, application.Channel);
            if (application.BankOfferId is { } offerId && offers is not null)
                (await offers.ForApplicationAsync(inn, offerId, application.Product, ct)).Apply(application.Id, clock.GetUtcNow());
        }
        application.ConfirmByClient(consents, revision, actor, clock.GetUtcNow());
        if (application.BankOfferId is { } idFromOffer && offers is not null)
        {
            var offer = await offers.GetAsync(idFromOffer, ct);
            if (application.AgentId is { } agentId && offer.AssignedTo(agentId, application.CompanyInn, clock.GetUtcNow()) && offer.Product == application.Product)
                offer.Apply(application.Id, clock.GetUtcNow());
        }
        try
        {
            await repository.SaveChangesAsync(ct);
        }
        catch (OpenApplicationExistsException)
        {
            // Клиент одновременно подал свою заявку на этот же продукт — БД пропустила только первую
            throw new DomainException("По этому продукту уже есть открытая заявка — продолжите её, чтобы не получить два кредита");
        }
        return application;
    }

    public async Task<LoanApplication> ReturnDraftAsync(string inn, Guid id, string? comment, int revision, string actor, CancellationToken ct)
    {
        var application = await GetOwnedAsync(inn, id, ct);
        application.ReturnToAgent(comment, revision, actor, clock.GetUtcNow());
        await repository.SaveChangesAsync(ct);
        return application;
    }

    private static DomainException DuplicateError(LoanApplication duplicate) =>
        new(duplicate.Status == ApplicationStatus.Disbursed
            ? $"У компании уже есть действующий овердрафт A-{duplicate.Number} — второй лимит не выдаём"
            : $"По этому продукту уже есть заявка A-{duplicate.Number} — продолжите её, чтобы не получить два кредита");

    /// <summary>
    /// Повтор с тем же Idempotency-Key отдаёт ту же заявку, но только для того же запроса: продукт, сумма, срок,
    /// цель, залог, поручительство и согласия. Сравниваем так, как заявка их сохранила (цель без пробелов по краям,
    /// залог обязателен для залогового продукта).
    /// </summary>
    private static LoanApplication SameRequest(LoanApplication existing, SubmitApplicationCommand command)
    {
        var collateral = command.Collateral || ProductCatalog.Get(command.Product).Collateral == CollateralPolicy.Required;
        var same = existing.Product == command.Product && (existing.BankOfferId == command.OfferId ||
            (existing.BankOfferId is null && existing.Source == ApplicationSource.BankOffer && command.OfferId.HasValue))
                   && existing.Amount == command.Amount
                   && existing.TermMonths == command.TermMonths
                   && existing.Purpose == command.Purpose.Trim()
                   && existing.Collateral == collateral
                   && existing.Pledge == (collateral ? command.Pledge : null)
                   && existing.Umbrella == command.Umbrella
                   && (existing.Tranches ?? []).SequenceEqual(command.Tranches is { Count: > 1 } plan ? plan.OrderBy(t => t.No) : [])
                   && existing.Consents == command.Consents;
        if (!same)
            throw new DomainException("Этот Idempotency-Key уже использован для заявки с другими параметрами — для новой заявки нужен новый ключ");
        return existing;
    }

    /// <summary>Заявка компании: чужая заявка неотличима от несуществующей (404), чтобы не раскрывать её наличие.</summary>
    public async Task<LoanApplication> GetOwnedAsync(string inn, Guid id, CancellationToken ct)
    {
        var application = await LoadAsync(id, ct);
        // Черновик, который агент ещё не отправлял, клиенту не виден
        if (application.CompanyInn != new Inn(inn).Value || !application.VisibleToClient) throw new NotFoundException($"Заявка {id} не найдена");
        return application;
    }

    public Task<LoanApplication> UploadDocumentAsync(Guid id, UploadedFile file, string actor, CancellationToken ct) =>
        UploadDocumentAsync(id, file, null, actor, ct);

    /// <summary>Загружает не клиент, а агент с доступом к нему: автор в журнале — агент.</summary>
    public Task<LoanApplication> UploadDocumentAsync(Guid id, UploadedFile file, Author author, CancellationToken ct) =>
        UploadDocumentAsync(id, file, author, author.Name, ct);

    private async Task<LoanApplication> UploadDocumentAsync(Guid id, UploadedFile file, Author? author, string actor, CancellationToken ct)
    {
        var application = await LoadAsync(id, ct);
        var detected = documentPolicy.Validate(file);
        var kind = file.DeclaredKind ?? detected;
        // Выписку разбираем сразу: битый, чужой или подправленный файл клиент видит в ответе, а не через день у аналитика
        var statement = kind == DocumentKind.BankStatement
            ? StatementParser.LooksLikeStatement(file)
                ? _statementParser.Parse(file.OpenRead, application.CompanyInn, DateOnly.FromDateTime(clock.GetLocalNow().DateTime))
                : throw new DomainException("Выписку нужно загрузить выгрузкой из банк-клиента: формат 1С (.txt, 1CClientBankExchange) или CSV. PDF не разобрать автоматически")
            : null;
        var safeName = documentPolicy.SafeName(file.FileName);
        byte[] hash;
        using (var raw = file.OpenRead()) hash = await System.Security.Cryptography.SHA256.HashDataAsync(raw, ct);
        var identity = System.Text.Encoding.UTF8.GetBytes($"{id:N}|{kind}|{Convert.ToHexString(hash)}|{safeName}");
        var documentId = new Guid(System.Security.Cryptography.SHA256.HashData(identity).AsSpan(0, 16));
        if (application.Documents.Any(d => d.Id == documentId)) return application;
        var document = new ApplicationDocument(documentId, safeName, file.ContentType, file.Length, kind, clock.GetUtcNow(), statement);
        if (author is { } by) application.AttachDocument(document, by, clock.GetUtcNow());
        else application.AttachDocument(document, actor, clock.GetUtcNow());
        if (documentStore is not null)
        {
            using var content = file.OpenRead();
            await documentStore.AddAsync(application.Id, document.Id, content, file.ContentType, ct);
        }
        await repository.SaveChangesAsync(ct);
        return application;
    }

    public Task<LoanApplication> AcceptOfferAsync(Guid id, string actor, CancellationToken ct) =>
        MutateAsync(id, a => a.AcceptOffer(actor, clock.GetUtcNow()), ct);

    public Task<LoanApplication> SignAsync(Guid id, string actor, CancellationToken ct) =>
        MutateAsync(id, a => a.Sign(actor, clock.GetUtcNow()), ct);

    public Task<LoanApplication> CancelAsync(Guid id, string actor, CancellationToken ct) =>
        MutateAsync(id, a => a.Cancel(actor, clock.GetUtcNow()), ct);

    /// <summary>
    /// Решение аналитика. Одобрение и контроферта пересчитываются движком на условиях аналитика и с текущими
    /// обязательствами клиента: пока заявка ждала, могли появиться новые заявки и выдачи.
    /// </summary>
    public async Task<LoanApplication> DecideAsync(Guid id, UnderwriterVerdict verdict, string underwriter, string? comment, CancellationToken ct, UnderwriterTerms? terms = null, string? login = null)
    {
        var application = await GetAsync(id, ct);
        var (exposures, reassess) = await ReassessmentAsync(application, ct);
        var ownDebt = DecisionEngine.Counted(exposures, application.Request.Product).Sum(e => e.Amount);
        application.DecideManually(verdict, underwriter, string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(), clock.GetUtcNow(), terms, reassess, ownDebt, login);
        await repository.SaveChangesAsync(ct);
        return application;
    }

    /// <summary>Что получится из контроферты на этих условиях: те же расчёт и проверки, что у решения, без изменения заявки.</summary>
    public async Task<CounterOfferPreview> PreviewCounterOfferAsync(Guid id, UnderwriterTerms terms, CancellationToken ct)
    {
        var application = await GetAsync(id, ct);
        var (_, reassess) = await ReassessmentAsync(application, ct);
        return application.PreviewCounterOffer(terms, reassess);
    }

    /// <summary>Пересчёт движком на условиях аналитика: снимок заявки и обязательства клиента на сейчас.</summary>
    private async Task<(IReadOnlyList<BankExposure> Exposures, Func<LoanRequest, Decision> Reassess)> ReassessmentAsync(LoanApplication application, CancellationToken ct)
    {
        var exposures = await OwnExposures.LoadAsync(repository, application.CompanyInn, application.Id, clock.GetUtcNow(), ct, loans);
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        return (exposures, request => _engine.Decide(
            application.ScoringBorrower ?? throw new DomainException("Нет данных обогащения для пересчёта"), request, today, exposures));
    }

    /// <summary>Аналитик перезапускает шаг заявки, на которой конвейер исчерпал повторы.</summary>
    public async Task<LoanApplication> RetryPipelineAsync(Guid id, string analyst, CancellationToken ct, string? login = null)
    {
        _ = await GetAsync(id, ct);
        return await MutateAsync(id, a => a.ResumePipeline(analyst, clock.GetUtcNow(), login), ct);
    }

    public Task<IReadOnlyList<LoanApplication>> ListStalledAsync(CancellationToken ct) => repository.ListStalledAsync(200, ct);

    /// <summary>Заявка глазами банка. Черновик, который клиент не подтвердил, банку не виден (404).</summary>
    public async Task<LoanApplication> GetAsync(Guid id, CancellationToken ct)
    {
        var application = await LoadAsync(id, ct);
        return application.SubmittedAt is not null ? application : throw new NotFoundException($"Заявка {id} не найдена");
    }

    /// <summary>
    /// Совокупный долг клиента для сводки аналитика: остаток кредитов из БКИ (на момент снимка), наши выдачи
    /// и другие заявки в работе (как в DSCR, <see cref="OwnExposures"/>) и запрошенная сумма этой заявки.
    /// </summary>
    public async Task<ClientDebt> ClientDebtAsync(LoanApplication application, CancellationToken ct)
    {
        var bank = await OwnExposures.LoadAsync(repository, application.CompanyInn, application.Id, clock.GetUtcNow(), ct, loans);
        return new ClientDebt(application.Snapshot?.Bureau.TotalDebt ?? 0, bank.Sum(e => e.Amount), application.Amount);
    }

    /// <summary>Заявки глазами клиента: без черновиков, которые агент ещё не отправлял.</summary>
    public async Task<IReadOnlyList<LoanApplication>> ListByCompanyAsync(string inn, CancellationToken ct) =>
        (await repository.ListByCompanyAsync(new Inn(inn).Value, ct)).Where(a => a.VisibleToClient).ToList();

    public Task<IReadOnlyList<LoanApplication>> ListForBackofficeAsync(ApplicationStatus? status, CancellationToken ct) =>
        repository.ListAsync(status, 200, ct);

    public async Task<LoanApplication> RecordCollateralReviewAsync(Guid id, CollateralFinding? kind, string? evidence, string analyst, string login, CancellationToken ct)
    {
        var application = await GetAsync(id, ct);
        application.RecordCollateralReview(kind ?? BankMessage.Interpret(evidence), evidence, analyst, login, clock.GetUtcNow());
        await repository.SaveChangesAsync(ct);
        return application;
    }

    public Task<LoanApplication> ConfirmStatementReceiptAsync(Guid id, Guid documentId, string analyst, string login, CancellationToken ct) =>
        MutateAsync(id, a => a.ConfirmStatementReceipt(documentId, analyst, login, clock.GetUtcNow()), ct);

    private async Task<LoanApplication> MutateAsync(Guid id, Action<LoanApplication> action, CancellationToken ct)
    {
        var application = await LoadAsync(id, ct);
        action(application);
        await repository.SaveChangesAsync(ct);
        return application;
    }

    private async Task<IReadOnlyList<Loan>> LoansAsync(string inn, CancellationToken ct) => loans is null ? [] : await loans.ListByCompanyAsync(inn, ct);

    private async Task<LoanApplication> LoadAsync(Guid id, CancellationToken ct) =>
        await repository.FindAsync(id, ct) ?? throw new NotFoundException($"Заявка {id} не найдена");
}
