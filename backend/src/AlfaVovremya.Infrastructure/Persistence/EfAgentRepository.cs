using AlfaVovremya.Application;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Notifications;
using AlfaVovremya.Domain.Agents;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Infrastructure.Persistence;

public sealed class EfAgentRepository(AppDbContext db) : IAgentRepository
{
    public Task<AgentMandate?> FindMandateAsync(Guid id, CancellationToken ct) => db.AgentMandates.FirstOrDefaultAsync(m => m.Id == id, ct);

    public Task<AgentMandate?> FindOpenMandateAsync(string agentId, string companyInn, CancellationToken ct) =>
        db.AgentMandates.FirstOrDefaultAsync(m => m.AgentId == agentId && m.CompanyInn == companyInn
            && (m.Status == MandateStatus.Pending || m.Status == MandateStatus.Active), ct);

    public async Task<IReadOnlyList<AgentMandate>> ListMandatesByCompanyAsync(string companyInn, CancellationToken ct) =>
        await db.AgentMandates.Where(m => m.CompanyInn == companyInn).OrderByDescending(m => m.RequestedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<AgentMandate>> ListMandatesByAgentAsync(string agentId, CancellationToken ct) =>
        await db.AgentMandates.Where(m => m.AgentId == agentId).OrderByDescending(m => m.RequestedAt).ToListAsync(ct);

    public void AddMandate(AgentMandate mandate) => db.AgentMandates.Add(mandate);

    public async Task<IReadOnlyList<AgentCommission>> ListCommissionsAsync(string? agentId, CancellationToken ct) =>
        await db.AgentCommissions.AsNoTracking().Where(c => agentId == null || c.AgentId == agentId).OrderByDescending(c => c.AccruedAt).ToListAsync(ct);

    public async Task SaveChangesAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Два одновременных запроса доступа к одному клиенту: индекс пропустил только первый
            throw new DuplicateRequestException(ex);
        }
    }
}

public sealed class EfNotificationRepository(AppDbContext db) : INotificationRepository
{
    public async Task<IReadOnlyList<Notification>> ListAsync(Recipient recipient, bool unreadOnly, int limit, CancellationToken ct) =>
        await For(recipient).AsNoTracking().Where(n => !unreadOnly || n.ReadAt == null).OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).Take(limit).ToListAsync(ct);

    public Task<int> CountUnreadAsync(Recipient recipient, CancellationToken ct) => For(recipient).CountAsync(n => n.ReadAt == null, ct);

    public Task<Notification?> FindAsync(Guid id, CancellationToken ct) => db.Notifications.FirstOrDefaultAsync(n => n.Id == id, ct);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public Task MarkAllReadAsync(Recipient recipient, DateTimeOffset now, CancellationToken ct) =>
        For(recipient).Where(n => n.ReadAt == null).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), ct);

    private IQueryable<Notification> For(Recipient recipient) =>
        db.Notifications.Where(n => n.Role == recipient.Role && n.RecipientId == recipient.Id);
}
