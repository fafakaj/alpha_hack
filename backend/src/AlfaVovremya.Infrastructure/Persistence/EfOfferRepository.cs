using AlfaVovremya.Application.Offers;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Offers;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AlfaVovremya.Infrastructure.Persistence;

public sealed class EfOfferRepository(AppDbContext db) : IOfferRepository
{
    public Task<BankOffer?> FindAsync(Guid id, CancellationToken ct) => db.BankOffers.FirstOrDefaultAsync(o => o.Id == id, ct);

    public async Task<IReadOnlyList<BankOffer>> ListByCompanyAsync(string inn, CancellationToken ct) =>
        await db.BankOffers.Where(o => o.CompanyInn == inn).OrderByDescending(o => o.CreatedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<BankOffer>> ListAsync(int limit, CancellationToken ct) =>
        await db.BankOffers.OrderByDescending(o => o.Status == OfferStatus.New).ThenByDescending(o => o.Priority).ThenByDescending(o => o.CreatedAt).Take(limit).ToListAsync(ct);

    public async Task<IReadOnlyList<BankOffer>> ListByAgentAsync(string agentId, CancellationToken ct) =>
        await db.BankOffers.Where(o => o.AgentId == agentId).OrderByDescending(o => o.Priority).ToListAsync(ct);

    public void Add(BankOffer offer) => db.BankOffers.Add(offer);

    public Task<OfferPreference?> FindPreferenceAsync(string inn, CancellationToken ct) => db.OfferPreferences.FirstOrDefaultAsync(p => p.CompanyInn == inn, ct);

    public void Add(OfferPreference preference) => db.OfferPreferences.Add(preference);

    public Task<OfferCampaign?> FindCampaignAsync(Guid id, CancellationToken ct) => db.OfferCampaigns.FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<IReadOnlyList<OfferCampaign>> ListCampaignsAsync(CancellationToken ct) => await db.OfferCampaigns.OrderByDescending(c => c.CreatedAt).ToListAsync(ct);

    public void Add(OfferCampaign campaign) => db.OfferCampaigns.Add(campaign);

    public async Task QueueScanAsync(string inn, CancellationToken ct)
    {
        if (await db.Outbox.AnyAsync(m => m.Kind == OutboxKind.OfferScan && m.Step == inn && m.ProcessedAt == null && m.LockedUntil == null, ct)) return;
        var now = await db.Database.SqlQuery<DateTimeOffset>($"SELECT now() AS \"Value\"").SingleAsync(ct);
        db.Outbox.Add(new OutboxMessage { Kind = OutboxKind.OfferScan, SubjectId = Guid.CreateVersion7(), Step = inn, CreatedAt = now, AvailableAt = now });
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> TrySaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is DbUpdateConcurrencyException || LostRace(ex))
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>
    /// Другой процесс записал те же предложения раньше: дубль или взаимная блокировка (EF вставляет строки в порядке ключей, и два скана
    /// занимают продукты в разном порядке). Жертву блокировки Npgsql оборачивает в InvalidOperationException, поэтому ищем причину внутри.
    /// </summary>
    private static bool LostRace(Exception? ex) =>
        ex is not null && (ex is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.DeadlockDetected } || LostRace(ex.InnerException));
}
