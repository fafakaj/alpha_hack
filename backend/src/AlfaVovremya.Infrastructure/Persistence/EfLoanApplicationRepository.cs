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

    public async Task<IReadOnlyList<LoanApplication>> ListAsync(ApplicationStatus? status, int limit, CancellationToken ct) =>
        await db.Applications
            .Where(a => status == null || a.Status == status)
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
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation } unique)
        {
            if (unique.ConstraintName == AppDbContext.OpenApplicationIndex) throw new OpenApplicationExistsException(ex);
            throw new DuplicateRequestException(ex);
        }
    }
}
