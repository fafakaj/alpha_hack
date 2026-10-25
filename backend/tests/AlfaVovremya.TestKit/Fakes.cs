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

    public Task<EnrichmentSnapshot> CollectAsync(string inn, BureauRequestKind bureauRequest, CancellationToken ct)
    {
        if (BureauDown) throw new ExternalSourceUnavailableException("БКИ");
        return Task.FromResult(ByInn(inn).Snapshot(clock.GetUtcNow()));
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

public sealed class FakeDocumentStore : IDocumentStore
{
    private readonly Dictionary<Guid, byte[]> _files = [];

    public void Add(Guid applicationId, Guid documentId, byte[] content) => _files[documentId] = content;

    public Task<byte[]?> GetAsync(Guid documentId, CancellationToken ct) => Task.FromResult(_files.GetValueOrDefault(documentId));

    public bool Contains(Guid documentId) => _files.ContainsKey(documentId);
}
