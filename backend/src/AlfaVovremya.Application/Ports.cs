using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;

namespace AlfaVovremya.Application;

/// <summary>Хранилище заявок. Реализация в Infrastructure (EF Core + Postgres), в тестах — в памяти.</summary>
public interface ILoanApplicationRepository
{
    Task<LoanApplication?> FindAsync(Guid id, CancellationToken ct);
    Task<LoanApplication?> FindByIdempotencyKeyAsync(string companyInn, string key, CancellationToken ct);
    Task<IReadOnlyList<LoanApplication>> ListByCompanyAsync(string companyInn, CancellationToken ct);
    Task<IReadOnlyList<LoanApplication>> ListAsync(ApplicationStatus? status, int limit, CancellationToken ct);
    void Add(LoanApplication application);

    /// <summary>Сохраняет изменения атомарно вместе с сообщениями outbox для шагов конвейера.</summary>
    Task SaveChangesAsync(CancellationToken ct);
}

public sealed record CompanySummary(string Inn, string Name, string ShortName, string UserName, string UserRole);

public enum BureauRequestKind
{
    /// <summary>Мягкий запрос для симулятора: не отражается в кредитной истории.</summary>
    Soft,
    Full,
}

/// <summary>Шлюз к внешним источникам данных о заёмщике (ЕГРЮЛ, ФНС, ГИР БО, БКИ, РКО).</summary>
public interface IBorrowerDataGateway
{
    Task<IReadOnlyList<CompanySummary>> ListDemoCompaniesAsync(CancellationToken ct);
    Task<CompanyRegistration?> FindRegistrationAsync(string inn, CancellationToken ct);
    Task<AccountProfile> GetAccountProfileAsync(string inn, CancellationToken ct);

    /// <summary>
    /// Собирает полный снимок. <paramref name="known"/> — ответы, полученные в прошлых попытках: их не запрашиваем снова.
    /// Если источник недоступен — бросает <see cref="ExternalSourceUnavailableException"/> с тем, что удалось получить.
    /// </summary>
    Task<EnrichmentSnapshot> CollectAsync(string inn, BureauRequestKind bureauRequest, CancellationToken ct, EnrichmentParts? known = null);
}

/// <summary>Хранилище содержимого документов заявки (в прототипе — таблица Postgres, в целевом — S3/MinIO с шифрованием).</summary>
public interface IDocumentStore
{
    Task SaveAsync(Guid applicationId, Guid documentId, string contentType, byte[] content, CancellationToken ct);
    Task<(string ContentType, byte[] Content)?> LoadAsync(Guid documentId, CancellationToken ct);
}

public sealed class ExternalSourceUnavailableException(string source, Exception? inner = null, EnrichmentParts? obtained = null)
    : Exception($"Источник «{source}» недоступен", inner)
{
    public string SourceName { get; } = source;

    /// <summary>Что успели получить от других источников до сбоя.</summary>
    public EnrichmentParts? Obtained { get; } = obtained;
}

public sealed class NotFoundException(string message) : Exception(message);

/// <summary>Параллельный запрос с тем же Idempotency-Key успел сохранить заявку раньше.</summary>
public sealed class DuplicateRequestException(Exception? inner = null) : Exception("Повторный запрос", inner);
