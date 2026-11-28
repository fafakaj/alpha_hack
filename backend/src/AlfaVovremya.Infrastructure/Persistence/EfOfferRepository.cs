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

    public async Task<IReadOnlyList<BankOffer>> CampaignCandidatesAsync(OfferCampaign campaign, DateTimeOffset now, CancellationToken ct) =>
        await db.BankOffers.Where(o => o.Status == OfferStatus.New && o.ValidUntil > now &&
                (o.PostponedUntil == null || o.PostponedUntil <= now) && o.Priority >= campaign.MinPriority &&
                (campaign.Product == null || o.Product == campaign.Product) && (campaign.Trigger == null || o.Trigger == campaign.Trigger))
            .OrderByDescending(o => o.Priority).ThenByDescending(o => o.CreatedAt).ThenBy(o => o.Id).ToListAsync(ct);

    public Task<Dictionary<string, int>> RecentSendCountsAsync(DateTimeOffset since, CancellationToken ct) =>
        db.BankOffers.Where(o => o.SentAt > since).GroupBy(o => o.CompanyInn)
            .Select(g => new { Inn = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Inn, g => g.Count, ct);

    public async Task<IReadOnlyList<BankOffer>> SentByCampaignAsync(Guid campaignId, CancellationToken ct) =>
        await db.BankOffers.Where(o => o.CampaignId == campaignId && o.Status == OfferStatus.Sent).ToListAsync(ct);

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
        // При пересчёте нескольких продуктов PostgreSQL может откатить одну из
        // конкурирующих транзакций с 40P01. Npgsql оборачивает её на уровне стратегии EF.
        catch (Exception ex) when (ex is DbUpdateConcurrencyException ||
            ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.DeadlockDetected })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
