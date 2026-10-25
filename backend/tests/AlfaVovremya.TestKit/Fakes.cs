using AlfaVovremya.Application;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;

namespace AlfaVovremya.TestKit;

/// <summary>Фиксированное «сейчас»: 20.10.2026, 12:00 МСК — дата, на которой откалиброваны персоны.</summary>
public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public static readonly DateTimeOffset Default = new(2026, 10, 20, 12, 0, 0, TimeSpan.FromHours(3));

    public FixedTimeProvider() : this(Default)
    {
    }

    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.CreateCustomTimeZone("MSK", TimeSpan.FromHours(3), "MSK", "MSK");
}

/// <summary>Шлюз к «внешним системам» поверх seed-персон, с выключателем недоступности БКИ.</summary>
public sealed class FakeBorrowerGateway(TimeProvider clock) : IBorrowerDataGateway
{
    public bool BureauDown { get; set; }

    public Task<IReadOnlyList<CompanySummary>> ListDemoCompaniesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CompanySummary>>(SeedPersonas.All.Select(p => new CompanySummary(p.Inn, p.Registration.Name, p.Id, p.UserName, "")).ToList());

    public Task<CompanyRegistration?> FindRegistrationAsync(string inn, CancellationToken ct) =>
        Task.FromResult(SeedPersonas.All.FirstOrDefault(p => p.Inn == inn)?.Registration);

    public Task<AccountProfile> GetAccountProfileAsync(string inn, CancellationToken ct) =>
        Task.FromResult(ByInn(inn).Account);

    /// <summary>Сколько раз запрашивали БКИ полным запросом — повтор после сбоя не должен запрашивать снова.</summary>
    public int FullBureauRequests { get; private set; }

    public Task<EnrichmentSnapshot> CollectAsync(string inn, BureauRequestKind bureauRequest, CancellationToken ct, EnrichmentParts? known = null)
    {
        var persona = ByInn(inn);
        if (BureauDown && known?.Bureau is null)
        {
            // Остальные источники ответили — их ответы сохраняются для повтора
            var obtained = new EnrichmentParts(persona.Registration, persona.Flags, persona.Statements, null, persona.Account, persona.Sme);
            throw new ExternalSourceUnavailableException("БКИ", null, obtained);
        }
        if (known?.Bureau is null && bureauRequest == BureauRequestKind.Full) FullBureauRequests++;
        return Task.FromResult(persona.Snapshot(clock.GetUtcNow()));
    }

    private static Persona ByInn(string inn) => SeedPersonas.All.Single(p => p.Inn == inn);
}

public sealed class InMemoryApplicationRepository : ILoanApplicationRepository
{
    private readonly List<LoanApplication> _items = [];

    public int Saves { get; private set; }

    public Task<LoanApplication?> FindAsync(Guid id, CancellationToken ct) => Task.FromResult(_items.FirstOrDefault(a => a.Id == id));

    public Task<LoanApplication?> FindByIdempotencyKeyAsync(string companyInn, string key, CancellationToken ct) =>
        Task.FromResult(_items.FirstOrDefault(a => a.CompanyInn == companyInn && a.IdempotencyKey == key));

    public Task<IReadOnlyList<LoanApplication>> ListByCompanyAsync(string companyInn, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<LoanApplication>>(_items.Where(a => a.CompanyInn == companyInn).ToList());

    public Task<IReadOnlyList<LoanApplication>> ListAsync(ApplicationStatus? status, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<LoanApplication>>(_items.Where(a => status is null || a.Status == status).Take(limit).ToList());

    public void Add(LoanApplication application) => _items.Add(application);

    public Task SaveChangesAsync(CancellationToken ct)
    {
        Saves++;
        foreach (var a in _items) a.ClearDomainEvents();
        return Task.CompletedTask;
    }
}

/// <summary>Хранилище документов в памяти.</summary>
public sealed class InMemoryDocumentStore : IDocumentStore
{
    public Dictionary<Guid, (string ContentType, byte[] Content)> Items { get; } = [];

    public Task SaveAsync(Guid applicationId, Guid documentId, string contentType, byte[] content, CancellationToken ct)
    {
        Items[documentId] = (contentType, content);
        return Task.CompletedTask;
    }

    public Task<(string ContentType, byte[] Content)?> LoadAsync(Guid documentId, CancellationToken ct) =>
        Task.FromResult<(string, byte[])?>(Items.TryGetValue(documentId, out var item) ? item : null);
}
