using AlfaVovremya.Application.Autonomy;
using AlfaVovremya.Domain.Autonomy;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Infrastructure.Persistence;

public sealed class EfAiActionRepository(AppDbContext db) : IAiActionRepository
{
    public Task<AiAction?> FindAsync(Guid id, CancellationToken ct) => db.AiActions.FirstOrDefaultAsync(a => a.Id == id, ct);

    public Task<int> CountSinceAsync(string actorId, DateTimeOffset since, CancellationToken ct) => db.AiActions.CountAsync(a => a.ActorId == actorId && a.At > since, ct);

    public async Task<IReadOnlyList<AiAction>> ListAsync(int limit, CancellationToken ct) => await db.AiActions.AsNoTracking().OrderByDescending(a => a.At).Take(limit).ToListAsync(ct);

    public void Add(AiAction action) => db.AiActions.Add(action);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}
