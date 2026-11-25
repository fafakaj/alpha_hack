using AlfaVovremya.Application.Autonomy;
using AlfaVovremya.Application.DraftChecks;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Autonomy;
using AlfaVovremya.Domain.DraftChecks;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Infrastructure.Persistence;

public sealed class EfDraftCheckRepository(AppDbContext db) : IDraftCheckRepository
{
    public async Task<IReadOnlyList<DraftCheck>> ListAsync(Guid applicationId, int revision, CancellationToken ct) =>
        await db.DraftChecks.Where(c => c.ApplicationId == applicationId && c.Revision == revision).ToListAsync(ct);

    public void Add(DraftCheck check) => db.DraftChecks.Add(check);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public async Task QueueAsync(Guid applicationId, int revision, CancellationToken ct)
    {
        var step = revision.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (await db.Outbox.AnyAsync(m => m.Kind == OutboxKind.DraftCheck && m.SubjectId == applicationId && m.Step == step && m.ProcessedAt == null && m.LockedUntil == null, ct)) return;
        var now = await db.Database.SqlQuery<DateTimeOffset>($"SELECT now() AS \"Value\"").SingleAsync(ct);
        db.Outbox.Add(new OutboxMessage { Kind = OutboxKind.DraftCheck, SubjectId = applicationId, Step = step, CreatedAt = now, AvailableAt = now });
        await db.SaveChangesAsync(ct);
    }
}

public sealed class EfAiActionRepository(AppDbContext db) : IAiActionRepository
{
    public Task<AiAction?> FindAsync(Guid id, CancellationToken ct) => db.AiActions.FirstOrDefaultAsync(a => a.Id == id, ct);

    public Task<int> CountSinceAsync(string actorId, DateTimeOffset since, CancellationToken ct) => db.AiActions.CountAsync(a => a.ActorId == actorId && a.At > since, ct);

    public async Task<IReadOnlyList<AiAction>> ListAsync(int limit, CancellationToken ct) => await db.AiActions.AsNoTracking().OrderByDescending(a => a.At).Take(limit).ToListAsync(ct);

    public void Add(AiAction action) => db.AiActions.Add(action);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}
