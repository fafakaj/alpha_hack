using AlfaVovremya.Domain.Offers;

namespace AlfaVovremya.Application.Offers;

public interface IOfferRepository
{
    Task<BankOffer?> FindAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<BankOffer>> ListByCompanyAsync(string inn, CancellationToken ct);
    Task<IReadOnlyList<BankOffer>> ListAsync(int limit, CancellationToken ct);
    Task<IReadOnlyList<BankOffer>> CampaignCandidatesAsync(OfferCampaign campaign, DateTimeOffset now, CancellationToken ct);
    Task<Dictionary<string, int>> RecentSendCountsAsync(DateTimeOffset since, CancellationToken ct);
    Task<IReadOnlyList<BankOffer>> SentByCampaignAsync(Guid campaignId, CancellationToken ct);
    Task<IReadOnlyList<BankOffer>> ListByAgentAsync(string agentId, CancellationToken ct);
    void Add(BankOffer offer);
    Task<OfferPreference?> FindPreferenceAsync(string inn, CancellationToken ct);
    void Add(OfferPreference preference);
    Task<OfferCampaign?> FindCampaignAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<OfferCampaign>> ListCampaignsAsync(CancellationToken ct);
    void Add(OfferCampaign campaign);

    /// <summary>Поставить компанию в очередь расчёта предложений; уже ждущую второй раз не ставит.</summary>
    Task QueueScanAsync(string inn, CancellationToken ct);

    /// <summary>false — одновременно изменили или уже есть открытое предложение на этот продукт.</summary>
    Task<bool> TrySaveAsync(CancellationToken ct);
}
