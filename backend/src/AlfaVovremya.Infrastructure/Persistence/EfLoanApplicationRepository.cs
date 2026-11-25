using AlfaVovremya.Application;
using AlfaVovremya.Domain.Applications;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Infrastructure.Persistence;

public sealed class EfLoanApplicationRepository(AppDbContext db) : ILoanApplicationRepository
{
    public Task<LoanApplication?> FindAsync(Guid id, CancellationToken ct) =>
        db.Applications.FirstOrDefaultAsync(a => a.Id == id, ct);

    public Task<LoanApplication?> FindByIdempotencyKeyAsync(string companyInn, string key, CancellationToken ct) =>
        db.Applications.FirstOrDefaultAsync(a => a.CompanyInn == companyInn && a.IdempotencyKey == key, ct);

    public async Task<IReadOnlyList<LoanApplication>> ListByCompanyAsync(string companyInn, CancellationToken ct) =>
        await db.Applications.Where(a => a.CompanyInn == companyInn).OrderByDescending(a => a.CreatedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<LoanApplication>> ListByAgentAsync(string agentId, CancellationToken ct) =>
        await db.Applications.Where(a => a.AgentId == agentId).OrderByDescending(a => a.UpdatedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<LoanApplication>> ListAgentChannelAsync(int limit, CancellationToken ct) =>
        await db.Applications
            .Where(a => a.Channel == ApplicationChannel.Agent && a.History.Any(h => h.To == ApplicationStatus.AwaitingClient))
            .OrderByDescending(a => a.UpdatedAt)
            .Take(limit)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<LoanApplication>> ListAsync(ApplicationStatus? status, int limit, CancellationToken ct) =>
        await db.Applications
            .Where(a => a.SubmittedAt != null && (status == null || a.Status == status))
            .OrderByDescending(a => a.StalledAt != null)
            .ThenByDescending(a => a.Status == ApplicationStatus.ManualReview)
            .ThenByDescending(a => a.UpdatedAt)
            .Take(limit)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<LoanApplication>> ListStalledAsync(int limit, CancellationToken ct) =>
        await db.Applications
            .Where(a => a.StalledAt != null) // любой переход статуса сбрасывает отметку
            .OrderBy(a => a.StalledAt)
            .Take(limit)
            .ToListAsync(ct);

    public void Add(LoanApplication application) => db.Applications.Add(application);

    public async Task SaveChangesAsync(CancellationToken ct)
    {
        try
        {
            if (NewIdempotencyKeys() is [_, ..] keys)
                await SaveKeyedAsync(keys, ct);
            else
                await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation } unique)
        {
            if (unique.ConstraintName == AppDbContext.OpenApplicationIndex) throw new OpenApplicationExistsException(ex);
            throw new DuplicateRequestException(ex);
        }
    }

    /// <summary>
    /// Новая заявка с Idempotency-Key: подачи с одним ключом идут по очереди (advisory lock на ключ до конца транзакции),
    /// и повтор узнаёт о первой заявке проверкой, а не нарушением уникального индекса. Иначе гонка двойного клика
    /// писала бы в лог EF и PostgreSQL ошибку 23505, хотя клиент штатно получает ту же заявку. Индекс остаётся страховкой.
    /// </summary>
    private async Task SaveKeyedAsync(IReadOnlyList<(string Inn, string Key)> keys, CancellationToken ct)
    {
        await using var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        foreach (var (inn, key) in keys)
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({inn + "/" + key}, 0))", ct);
            if (await db.Applications.AnyAsync(a => a.CompanyInn == inn && a.IdempotencyKey == key, ct))
                throw new DuplicateRequestException();
        }
        await db.SaveChangesAsync(ct);
        if (own is not null) await own.CommitAsync(ct);
    }

    private List<(string Inn, string Key)> NewIdempotencyKeys() =>
        db.ChangeTracker.Entries<LoanApplication>()
            .Where(e => e.State == EntityState.Added && e.Entity.IdempotencyKey is not null)
            .Select(e => (e.Entity.CompanyInn, e.Entity.IdempotencyKey!))
            .ToList();
}
