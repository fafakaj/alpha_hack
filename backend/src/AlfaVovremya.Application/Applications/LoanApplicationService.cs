using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;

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
    decimal? CollateralValue = null);

public sealed record UploadedFile(string FileName, string ContentType, byte[] Content, DocumentKind? DeclaredKind = null);

/// <summary>Сценарии клиента и андеррайтера над заявкой. Бизнес-правила — в агрегате, здесь оркестрация.</summary>
public sealed class LoanApplicationService(
    ILoanApplicationRepository repository,
    IBorrowerDataGateway gateway,
    DocumentPolicy documentPolicy,
    StatementParser statementParser,
    IDocumentStore documents,
    TimeProvider clock)
{
    public async Task<LoanApplication> SubmitAsync(string inn, SubmitApplicationCommand command, string actor, string? idempotencyKey, CancellationToken ct)
    {
        var companyInn = new Inn(inn);
        if (idempotencyKey is not null)
        {
            // Повторная отправка с тем же ключом (двойной клик, ретрай сети) не создаёт дубль
            var existing = await repository.FindByIdempotencyKeyAsync(companyInn.Value, idempotencyKey, ct);
            if (existing is not null)
            {
                if (existing.Product != command.Product || existing.Amount != command.Amount || existing.TermMonths != command.TermMonths || existing.CompanyInn != companyInn.Value)
                    throw new DomainException("Этот Idempotency-Key уже использован для заявки с другими параметрами — для новой заявки нужен новый ключ");
                return existing;
            }
        }

        _ = await gateway.FindRegistrationAsync(companyInn.Value, ct)
            ?? throw new NotFoundException($"Компания с ИНН {companyInn} не найдена в реестре");

        if (OwnExposures.Duplicate(await repository.ListByCompanyAsync(companyInn.Value, ct), command.Product) is { } duplicate)
            throw new DomainException(duplicate.Status == ApplicationStatus.Disbursed
                ? $"У компании уже есть действующий овердрафт A-{duplicate.Number} — второй лимит не выдаём"
                : $"По этому продукту уже есть заявка A-{duplicate.Number} — продолжите её, чтобы не получить два кредита");

        var application = LoanApplication.Submit(
            companyInn,
            command.Product,
            command.Amount,
            command.TermMonths,
            command.Purpose,
            command.Collateral,
            command.Umbrella,
            command.Consents,
            command.Source,
            actor,
            idempotencyKey,
            clock.GetUtcNow(),
            command.CollateralValue);
        repository.Add(application);
        try
        {
            await repository.SaveChangesAsync(ct);
        }
        catch (DuplicateRequestException) when (idempotencyKey is not null)
        {
            // Двойной клик: два одинаковых запроса пришли одновременно — отдаём ту заявку, что сохранилась первой
            return await repository.FindByIdempotencyKeyAsync(companyInn.Value, idempotencyKey, ct)
                ?? throw new DomainException("Повторите запрос");
        }
        return application;
    }

    /// <summary>Заявка компании: чужая заявка неотличима от несуществующей (404), чтобы не раскрывать её наличие.</summary>
    public async Task<LoanApplication> GetOwnedAsync(string inn, Guid id, CancellationToken ct)
    {
        var application = await LoadAsync(id, ct);
        if (application.CompanyInn != new Inn(inn).Value) throw new NotFoundException($"Заявка {id} не найдена");
        return application;
    }

    /// <summary>
    /// Документ сохраняется в хранилище с отпечатком SHA-256. Выписка (1С или CSV) разбирается сразу: если формат не тот,
    /// период короче 3 месяцев или счёт чужой — клиент видит причину, а заявка не идёт дальше на пустом файле.
    /// </summary>
    public async Task<LoanApplication> UploadDocumentAsync(Guid id, UploadedFile file, string actor, CancellationToken ct)
    {
        var application = await LoadAsync(id, ct);
        var detected = documentPolicy.Validate(file);
        if (file.DeclaredKind == DocumentKind.BankStatement && detected != DocumentKind.BankStatement)
            throw new DomainException("Выписку загрузите выгрузкой из интернет-банка в формате 1С (TXT) или CSV — PDF банк не может разобрать автоматически");
        var kind = detected;
        var statement = kind == DocumentKind.BankStatement ? statementParser.Parse(file.Content, application.CompanyInn).Profile : null;
        var now = clock.GetUtcNow();
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file.Content));
        var document = new ApplicationDocument(Guid.NewGuid(), documentPolicy.SafeName(file.FileName), file.ContentType, file.Content.LongLength, kind, now, sha);
        application.AttachDocument(document, actor, now, statement);
        await documents.SaveAsync(application.Id, document.Id, file.ContentType, file.Content, ct);
        await repository.SaveChangesAsync(ct);
        return application;
    }

    public Task<LoanApplication> AcceptOfferAsync(Guid id, string actor, CancellationToken ct) =>
        MutateAsync(id, a => a.AcceptOffer(actor, clock.GetUtcNow()), ct);

    public Task<LoanApplication> SignAsync(Guid id, string actor, string? offerDigest, CancellationToken ct) =>
        MutateAsync(id, a => a.Sign(actor, offerDigest, clock.GetUtcNow()), ct);

    public Task<LoanApplication> RestartPipelineAsync(Guid id, string actor, CancellationToken ct) =>
        MutateAsync(id, a => a.RestartPipeline(actor, clock.GetUtcNow()), ct);

    public Task<LoanApplication> CancelAsync(Guid id, string actor, CancellationToken ct) =>
        MutateAsync(id, a => a.Cancel(actor, clock.GetUtcNow()), ct);

    public Task<LoanApplication> DecideAsync(Guid id, UnderwriterVerdict verdict, string underwriter, string? comment, CancellationToken ct, UnderwriterTerms? terms = null) =>
        MutateAsync(id, a => a.DecideManually(verdict, underwriter, string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(), clock.GetUtcNow(), terms), ct);

    public Task<LoanApplication> GetAsync(Guid id, CancellationToken ct) => LoadAsync(id, ct);

    public Task<IReadOnlyList<LoanApplication>> ListByCompanyAsync(string inn, CancellationToken ct) =>
        repository.ListByCompanyAsync(new Inn(inn).Value, ct);

    public Task<IReadOnlyList<LoanApplication>> ListForBackofficeAsync(ApplicationStatus? status, CancellationToken ct) =>
        repository.ListAsync(status, 200, ct);

    private async Task<LoanApplication> MutateAsync(Guid id, Action<LoanApplication> action, CancellationToken ct)
    {
        var application = await LoadAsync(id, ct);
        action(application);
        await repository.SaveChangesAsync(ct);
        return application;
    }

    private async Task<LoanApplication> LoadAsync(Guid id, CancellationToken ct) =>
        await repository.FindAsync(id, ct) ?? throw new NotFoundException($"Заявка {id} не найдена");
}
