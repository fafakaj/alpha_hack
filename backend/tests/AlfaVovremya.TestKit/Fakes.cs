using System.Collections.Concurrent;
using AlfaVovremya.Application;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Lending;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Lending;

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

/// <summary>Шлюз к «внешним системам» поверх seed-персон: любой источник можно «выключить», вызовы считаются по источникам.</summary>
public sealed class FakeBorrowerGateway(TimeProvider clock) : IBorrowerDataGateway
{
    private readonly ConcurrentDictionary<string, int> _calls = new();

    /// <summary>Недоступные источники (имена из <see cref="EnrichmentSources"/>).</summary>
    public ConcurrentDictionary<string, bool> Down { get; } = new();

    /// <summary>Поступления последних 30 дней к обычным — как переключатель mock-external.</summary>
    public decimal IncomeFactor { get; set; } = 1;

    public bool BureauDown
    {
        get => Down.ContainsKey(EnrichmentSources.Bureau);
        set
        {
            if (value) Down[EnrichmentSources.Bureau] = true;
            else Down.TryRemove(EnrichmentSources.Bureau, out _);
        }
    }

    /// <summary>Вызывается перед сбором снимка (один раз — обнулите внутри): например, «клиент изменил заявку во время шага».</summary>
    public Func<Task>? BeforeCollect { get; set; }

    /// <summary>Сколько раз источник запрашивали при сборе снимка.</summary>
    public int Calls(string source) => _calls.GetValueOrDefault(source);

    /// <summary>Компании, которые есть в реестре, но не в списке демо-компаний (как новый клиент из онбординга).</summary>
    public HashSet<string> NotInDemoList { get; } = [];

    public Task<IReadOnlyList<CompanySummary>> ListDemoCompaniesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CompanySummary>>(SeedPersonas.All.Where(p => !NotInDemoList.Contains(p.Inn)).Select(p => new CompanySummary(p.Inn, p.Registration.Name, p.Id, p.UserName, "")).ToList());

    public Task<CompanyRegistration?> FindRegistrationAsync(string inn, CancellationToken ct) =>
        Task.FromResult(SeedPersonas.All.FirstOrDefault(p => p.Inn == inn)?.Registration);

    public Task<AccountProfile> GetAccountProfileAsync(string inn, CancellationToken ct) =>
        Ask(EnrichmentSources.Account, ByInn(inn).Account) is { } account
            ? Task.FromResult(account with { RecentIncomeFactor = IncomeFactor })
            : throw new ExternalSourceUnavailableException(EnrichmentSources.Account);

    public async Task<EnrichmentSnapshot> CollectAsync(string inn, BureauRequestKind bureauRequest, CancellationToken ct)
    {
        var result = await CollectMissingAsync(inn, PartialSnapshot.Empty, bureauRequest, ct);
        return result.Unavailable.Count == 0
            ? result.Collected.ToSnapshot(clock.GetUtcNow())
            : throw new ExternalSourceUnavailableException(result.Unavailable[0]);
    }

    public async Task<CollectionResult> CollectMissingAsync(string inn, PartialSnapshot collected, BureauRequestKind bureauRequest, CancellationToken ct)
    {
        if (BeforeCollect is { } before) await before();
        var persona = ByInn(inn);
        var result = new PartialSnapshot(
            collected.Registration ?? Ask(EnrichmentSources.Registry, persona.Registration),
            collected.Flags ?? Ask(EnrichmentSources.RiskFlags, persona.Flags),
            collected.Statements ?? Ask(EnrichmentSources.Statements, persona.Statements),
            collected.Bureau ?? Ask(EnrichmentSources.Bureau, persona.Bureau),
            collected.Account ?? Ask(EnrichmentSources.Account, persona.Account));
        return new CollectionResult(result, result.Missing);
    }

    private T? Ask<T>(string source, T answer) where T : class
    {
        _calls.AddOrUpdate(source, 1, (_, n) => n + 1);
        return Down.ContainsKey(source) ? null : answer;
    }

    private static Persona ByInn(string inn) => SeedPersonas.All.Single(p => p.Inn == inn);
}

public sealed class InMemoryApplicationRepository : ILoanApplicationRepository
{
    private readonly List<LoanApplication> _items = [];

    public int Saves { get; private set; }

    public InMemoryLoanRepository Loans { get; } = new();

    public Task<LoanApplication?> FindAsync(Guid id, CancellationToken ct) => Task.FromResult(_items.FirstOrDefault(a => a.Id == id));

    public Task<LoanApplication?> FindByIdempotencyKeyAsync(string companyInn, string key, CancellationToken ct) =>
        Task.FromResult(_items.FirstOrDefault(a => a.CompanyInn == companyInn && a.IdempotencyKey == key));

    public Task<IReadOnlyList<LoanApplication>> ListByCompanyAsync(string companyInn, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<LoanApplication>>(_items.Where(a => a.CompanyInn == companyInn).ToList());

    public Task<IReadOnlyList<LoanApplication>> ListAsync(ApplicationStatus? status, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<LoanApplication>>(_items.Where(a => a.SubmittedAt is not null && (status is null || a.Status == status)).Take(limit).ToList());

    public Task<IReadOnlyList<LoanApplication>> ListAgentChannelAsync(int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<LoanApplication>>(_items.Where(a => a.Channel == ApplicationChannel.Agent && a.VisibleToClient).Take(limit).ToList());

    public Task<IReadOnlyList<LoanApplication>> ListByAgentAsync(string agentId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<LoanApplication>>(_items.Where(a => a.AgentId == agentId).ToList());

    public Task<IReadOnlyList<LoanApplication>> ListStalledAsync(int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<LoanApplication>>(_items.Where(a => a.IsStalled).OrderBy(a => a.StalledAt).Take(limit).ToList());

    public void Add(LoanApplication application) => _items.Add(application);

    public Task SaveChangesAsync(CancellationToken ct)
    {
        Saves++;
        foreach (var a in _items)
        {
            if (a.DomainEvents.OfType<ApplicationStatusChanged>().FirstOrDefault(e => e.To == ApplicationStatus.Disbursed) is { } disbursed) Loans.Issue(a, disbursed.OccurredAt);
            a.ClearDomainEvents();
        }
        return Task.CompletedTask;
    }
}

public sealed class FakeDocumentStore : IDocumentStore
{
    public Dictionary<Guid, byte[]> Files { get; } = [];

    public bool Contains(Guid documentId) => Files.ContainsKey(documentId);

    public async Task AddAsync(Guid applicationId, Guid documentId, Stream content, string contentType, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, ct);
        Files[documentId] = buffer.ToArray();
    }

    public Task<Stream?> OpenAsync(Guid documentId, CancellationToken ct) => Task.FromResult<Stream?>(Files.TryGetValue(documentId, out var bytes) ? new MemoryStream(bytes) : null);
}

/// <summary>Доступы агентов в памяти; вознаграждения пишет БД (AppDbContext), здесь их нет.</summary>
public sealed class InMemoryAgentRepository : IAgentRepository
{
    public Task<T> WithCreationLockAsync<T>(string agentId, string inn, Func<Task<T>> create, CancellationToken ct) => create();
    public Task<T> WithRevocationLockAsync<T>(Guid id, string inn, Func<Task<T>> revoke, CancellationToken ct) => revoke();

    private readonly List<AgentMandate> _mandates = [];

    public Task<AgentMandate?> FindMandateAsync(Guid id, CancellationToken ct) => Task.FromResult(_mandates.FirstOrDefault(m => m.Id == id));

    public Task<AgentMandate?> FindOpenMandateAsync(string agentId, string companyInn, CancellationToken ct) =>
        Task.FromResult(_mandates.FirstOrDefault(m => m.AgentId == agentId && m.CompanyInn == companyInn && m.Status is (MandateStatus.Pending or MandateStatus.Active)));

    public Task<IReadOnlyList<AgentMandate>> ListMandatesByCompanyAsync(string companyInn, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<AgentMandate>>(_mandates.Where(m => m.CompanyInn == companyInn).ToList());

    public Task<IReadOnlyList<AgentMandate>> ListMandatesByAgentAsync(string agentId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<AgentMandate>>(_mandates.Where(m => m.AgentId == agentId).ToList());

    public void AddMandate(AgentMandate mandate) => _mandates.Add(mandate);

    public Task<IReadOnlyList<AgentCommission>> ListCommissionsAsync(string? agentId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<AgentCommission>>([]);

    public Task SaveChangesAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Кредиты в памяти: появляются при выдаче, как в AppDbContext.</summary>
public sealed class InMemoryLoanRepository : ILoanRepository
{
    private readonly List<Loan> _items = [];

    public Task<IReadOnlyDictionary<Guid, decimal>> DisbursementsAsync(Guid[] applicationIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(_items.Where(l => applicationIds.Contains(l.ApplicationId))
            .ToDictionary(l => l.ApplicationId, l => l.Operations
                .Where(o => o.Kind is LoanOperationKind.Disbursement or LoanOperationKind.Draw).Sum(o => o.Amount)));

    public void Issue(LoanApplication application, DateTimeOffset at)
    {
        if (_items.All(l => l.ApplicationId != application.Id) && Loan.For(application, at) is { } loan) _items.Add(loan);
    }

    public Task<Loan?> FindAsync(Guid id, CancellationToken ct) => Task.FromResult(_items.FirstOrDefault(l => l.Id == id));

    public Task<IReadOnlyList<Loan>> ListByCompanyAsync(string companyInn, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Loan>>(_items.Where(l => l.CompanyInn == companyInn).ToList());

    public Task<IReadOnlyList<LoanRow>> ListAsync(LoanStatus? status, DelayBucket? delay, SignalCode? signal, int limit, CancellationToken ct) => throw new NotSupportedException("Портфель — только на PostgreSQL");

    public Task<IReadOnlyList<PortfolioCell>> PortfolioAsync(CancellationToken ct) => throw new NotSupportedException("Портфель — только на PostgreSQL");

    public Task<IReadOnlyList<LoanRequestRow>> RequestsAsync(CancellationToken ct) => throw new NotSupportedException("Портфель — только на PostgreSQL");

    public Task<IReadOnlyList<BucketMigration>> MigrationsAsync(CancellationToken ct) => throw new NotSupportedException("Портфель — только на PostgreSQL");

    public Task<IReadOnlyList<Guid>> OpenIdsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Guid>>(_items.Select(l => l.Id).ToList());

    public Task<bool> TrySaveAsync(CancellationToken ct) => Task.FromResult(true);

    public Task QueueDaysAsync(Guid loanId, LoanDays days, CancellationToken ct) => Task.CompletedTask;
}
