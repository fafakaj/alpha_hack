using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;

namespace AlfaVovremya.Application;

/// <summary>Хранилище заявок. Реализация в Infrastructure (EF Core + Postgres), в тестах — в памяти.</summary>
public interface ILoanApplicationRepository
{
    Task<LoanApplication?> FindAsync(Guid id, CancellationToken ct);
    Task<LoanApplication?> FindByIdempotencyKeyAsync(string companyInn, string key, CancellationToken ct);
    Task<IReadOnlyList<LoanApplication>> ListByCompanyAsync(string companyInn, CancellationToken ct);
    Task<IReadOnlyList<LoanApplication>> ListByAgentAsync(string agentId, CancellationToken ct);

    /// <summary>Заявки всех агентов, которые клиент уже видел, — для метрик канала.</summary>
    Task<IReadOnlyList<LoanApplication>> ListAgentChannelAsync(int limit, CancellationToken ct);

    /// <summary>Заявки банка: только подтверждённые клиентом. Черновики агентов (и отменённые до отправки) сюда не попадают.</summary>
    Task<IReadOnlyList<LoanApplication>> ListAsync(ApplicationStatus? status, int limit, CancellationToken ct);

    /// <summary>Заявки, которые конвейер не смог продвинуть сам (dead letter): ждут аналитика, самые старые — первыми.</summary>
    Task<IReadOnlyList<LoanApplication>> ListStalledAsync(int limit, CancellationToken ct);
    void Add(LoanApplication application);

    /// <summary>Сохраняет изменения атомарно вместе с сообщениями outbox для шагов конвейера.</summary>
    Task SaveChangesAsync(CancellationToken ct);
}

/// <summary>
/// Хранилище содержимого документов. Файл загружается до записи в БД: сбой загрузки — исключение, и заявка не меняется;
/// запись о файле сохраняется в той же транзакции, что и заявка, — документ без файла не появится.
/// </summary>
public interface IDocumentStore
{
    Task AddAsync(Guid applicationId, Guid documentId, Stream content, string contentType, CancellationToken ct);

    /// <summary>Поток закрывает тот, кто открыл; null — файла нет.</summary>
    Task<Stream?> OpenAsync(Guid documentId, CancellationToken ct);
}

/// <summary>Снимки источников закрытых заявок, вынесенные из БД (J10-R8). null — в архиве нет.</summary>
public interface ISnapshotArchive
{
    Task<EnrichmentSnapshot?> FindAsync(Guid applicationId, CancellationToken ct);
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

    /// <summary>Собирает полный снимок. Если источник недоступен — бросает <see cref="ExternalSourceUnavailableException"/>.</summary>
    Task<EnrichmentSnapshot> CollectAsync(string inn, BureauRequestKind bureauRequest, CancellationToken ct);

    /// <summary>
    /// Запрашивает только источники, которых нет в <paramref name="collected"/>. Недоступный источник не прерывает
    /// сбор: ответы остальных возвращаются вместе с уже собранными, а сам источник — в <see cref="CollectionResult.Unavailable"/>.
    /// </summary>
    Task<CollectionResult> CollectMissingAsync(string inn, PartialSnapshot collected, BureauRequestKind bureauRequest, CancellationToken ct);
}

/// <summary>Что собрано (включая полученное раньше) и какие источники не ответили.</summary>
public sealed record CollectionResult(PartialSnapshot Collected, IReadOnlyList<string> Unavailable);

public sealed class ExternalSourceUnavailableException(string source, Exception? inner = null)
    : Exception($"Источник «{source}» недоступен", inner)
{
    public string SourceName { get; } = source;
}

public sealed class NotFoundException(string message) : Exception(message);

/// <summary>Параллельный запрос с тем же Idempotency-Key успел сохранить заявку раньше.</summary>
public sealed class DuplicateRequestException(Exception? inner = null) : Exception("Повторный запрос", inner);

/// <summary>Параллельный запрос успел сохранить открытую заявку компании на тот же продукт (уникальный индекс в БД).</summary>
public sealed class OpenApplicationExistsException(Exception? inner = null) : Exception("По продукту уже есть открытая заявка", inner);
