using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Feed;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Offers;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Application.Offers;

public sealed record CampaignPreview(int Companies, int Offers, int ExcludedByFrequency, int ExcludedByControl);

public sealed record FunnelRow(string Key, int Calculated, int Sent, int Viewed, int Applied, int Approved, int Disbursed, decimal DisbursedAmount, int Dismissed, double? MedianDaysToApply);

/// <param name="Effect">Разница долей заявок между группой показа и контрольной; null — данных мало.</param>
public sealed record OfferMetrics(FunnelRow Total, IReadOnlyList<FunnelRow> ByChannel, IReadOnlyList<FunnelRow> ByTrigger, IReadOnlyList<FunnelRow> ByProduct, IReadOnlyList<DismissReason> DismissReasons,
    int ShownCompanies, int ControlCompanies, decimal? ShownRate, decimal? ControlRate, decimal? Effect, string EffectNote, double? MedianDaysToApply, int LoansFromOffers, int LoansFromOffersOverdue);

public sealed record DismissReason(string Reason, int Count);

/// <summary>Чем кончилась заявка по предложению и что изменилось, если условия хуже.</summary>
public sealed record OfferResult(ApplicationStatus Status, decimal? Amount, decimal? Rate, string? Explanation);

/// <summary>Предложения банка: клиент, менеджер, кампании, измерение. Частотные ограничения — в одном месте, для всех каналов.</summary>
public sealed class OfferService(
    IOfferRepository offers,
    ILoanApplicationRepository applications,
    Lending.ILoanRepository loans,
    IAgentRepository agents,
    RadarControlGroup control,
    TimeProvider clock)
{
    // ---------- Клиент ----------

    public async Task<IReadOnlyList<BankOffer>> ListForClientAsync(string inn, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return [.. (await offers.ListByCompanyAsync(new Inn(inn).Value, ct)).Where(o => o.VisibleToClient(now)).OrderByDescending(o => o.Priority)];
    }

    public async Task<BankOffer> ViewAsync(string inn, Guid id, CancellationToken ct) => await ChangeOwnAsync(inn, id, o => o.View(clock.GetUtcNow()), ct);

    public async Task<BankOffer> DismissAsync(string inn, Guid id, string? reason, CancellationToken ct) => await ChangeOwnAsync(inn, id, o => o.Dismiss(reason, clock.GetUtcNow()), ct);

    public async Task<OfferPreference> PreferenceAsync(string inn, CancellationToken ct) => await offers.FindPreferenceAsync(new Inn(inn).Value, ct) ?? new OfferPreference(new Inn(inn).Value);

    public async Task<OfferPreference> SetPreferenceAsync(string inn, bool enabled, bool softBureau, CancellationToken ct)
    {
        var company = new Inn(inn).Value;
        var preference = await offers.FindPreferenceAsync(company, ct);
        if (preference is null)
        {
            preference = new OfferPreference(company);
            offers.Add(preference);
        }
        preference.Set(enabled, softBureau, clock.GetUtcNow());
        // Отключил — открытые предложения больше не показываем
        if (!enabled)
            foreach (var o in (await offers.ListByCompanyAsync(company, ct)).Where(o => o.IsOpen)) o.Withdraw(clock.GetUtcNow());
        await SaveAsync(ct);
        return preference;
    }

    /// <summary>Предложение для заявки: своё, действующее, на этот продукт. Чужое — 404, просроченное и другой продукт — 422.</summary>
    public async Task<BankOffer> ForApplicationAsync(string inn, Guid id, ProductCode product, CancellationToken ct)
    {
        var offer = await OwnAsync(inn, id, ct);
        if (offer.ValidUntil <= clock.GetUtcNow() || offer.Status is not (OfferStatus.Sent or OfferStatus.Viewed)) throw new DomainException("Предложение уже не действует: подайте обычную заявку");
        if (offer.RenewalLoanId is not null) throw new DomainException("Продлите действующий лимит в карточке договора");
        if (offer.Product != product) throw new DomainException("Предложение на другой продукт");
        return offer;
    }

    public async Task<OfferResult?> ResultAsync(BankOffer offer, CancellationToken ct)
    {
        if (offer.ApplicationId is not { } id || await applications.FindAsync(id, ct) is not { } application) return null;
        var decided = application.Decision;
        string? explanation = null;
        if (application.Status == ApplicationStatus.Rejected || decided?.Offer is { } o && (o.Amount < offer.Amount || o.Rate > offer.Rate))
            explanation = "С расчёта предложения изменились данные: " + (decided?.StopFactors.FirstOrDefault() ?? decided?.LimitReason?.Text
                ?? (offer.WithBureau ? "оценка по свежим данным другая" : "предложение считали без бюро, а заявка учла кредиты в других банках"));
        return new(application.Status, decided?.Offer?.Amount, decided?.Offer?.Rate, explanation);
    }

    // ---------- Агент: только при действующем доступе (R10). Метод API — в кабинете агента ----------

    public async Task<BankOffer?> FindAssignedAsync(AgentRef agent, string inn, Guid id, CancellationToken ct)
    {
        var offer = await offers.FindAsync(id, ct);
        return offer?.AssignedTo(agent.Id, inn, clock.GetUtcNow()) == true ? offer : null;
    }

    public async Task<IReadOnlyList<BankOffer>> ListForAgentAsync(AgentRef agent, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var allowed = (await agents.ListMandatesByAgentAsync(agent.Id, ct)).Where(m => m.Allows(MandateRights.PrepareApplications, now)).Select(m => m.CompanyInn).ToHashSet();
        return [.. (await offers.ListByAgentAsync(agent.Id, ct)).Where(o => allowed.Contains(o.CompanyInn) && o.AssignedTo(agent.Id, o.CompanyInn, now))];
    }

    // ---------- Менеджер ----------

    public Task<IReadOnlyList<BankOffer>> ListAsync(CancellationToken ct) => offers.ListAsync(500, ct);

    public async Task<BankOffer> GetAsync(Guid id, CancellationToken ct) => await offers.FindAsync(id, ct) ?? throw new NotFoundException($"Предложение {id} не найдено");

    public Task<IReadOnlyList<BankOffer>> HistoryAsync(string inn, CancellationToken ct) => offers.ListByCompanyAsync(inn, ct);

    public async Task<BankOffer> SendAsync(Guid id, string by, CancellationToken ct)
    {
        var offer = await GetAsync(id, ct);
        await EnsureFrequencyAsync(offer.CompanyInn, ct);
        offer.Send(OfferChannel.Client, by, clock.GetUtcNow());
        await SaveAsync(ct);
        return offer;
    }

    public async Task<BankOffer> AssignAsync(Guid id, string agentId, string by, CancellationToken ct)
    {
        var offer = await GetAsync(id, ct);
        var now = clock.GetUtcNow();
        if (offer.RenewalLoanId is not null) throw new DomainException("Запрос на продление подписывает клиент в кабинете кредита");
        if (!(await agents.ListMandatesByCompanyAsync(offer.CompanyInn, ct)).Any(m => m.AgentId == agentId && m.Allows(MandateRights.PrepareApplications, now)))
            throw new DomainException("У агента нет действующего доступа к клиенту с правом готовить заявки");
        await EnsureFrequencyAsync(offer.CompanyInn, ct);
        offer.Send(OfferChannel.Agent, by, now, agentId);
        await SaveAsync(ct);
        return offer;
    }

    /// <summary>Кому из агентов можно передать предложение: у кого действующий доступ.</summary>
    public async Task<IReadOnlyList<AgentMandate>> AgentsForAsync(string inn, CancellationToken ct) =>
        [.. (await agents.ListMandatesByCompanyAsync(inn, ct)).Where(m => m.Allows(MandateRights.PrepareApplications, clock.GetUtcNow()))];

    public async Task<BankOffer> WithdrawAsync(Guid id, CancellationToken ct) => await ChangeAsync(await GetAsync(id, ct), o => o.Withdraw(clock.GetUtcNow()), ct);

    public async Task<BankOffer> PostponeAsync(Guid id, int days, CancellationToken ct) => await ChangeAsync(await GetAsync(id, ct), o => o.Postpone(clock.GetUtcNow().AddDays(days), clock.GetUtcNow()), ct);

    // ---------- Кампании ----------

    public Task<IReadOnlyList<OfferCampaign>> CampaignsAsync(CancellationToken ct) => offers.ListCampaignsAsync(ct);

    public async Task<OfferCampaign> CreateCampaignAsync(string? name, ProductCode? product, OfferTrigger? trigger, decimal minPriority, string by, CancellationToken ct)
    {
        var campaign = new OfferCampaign(name ?? "", product, trigger, minPriority, by, clock.GetUtcNow());
        offers.Add(campaign);
        await SaveAsync(ct);
        return campaign;
    }

    public async Task<CampaignPreview> PreviewAsync(Guid id, CancellationToken ct)
    {
        var (send, frequency, controlled) = await SegmentAsync(await CampaignAsync(id, ct), ct);
        return new(send.Select(o => o.CompanyInn).Distinct().Count(), send.Count, frequency, controlled);
    }

    public async Task<OfferCampaign> LaunchAsync(Guid id, string by, CancellationToken ct)
    {
        var campaign = await CampaignAsync(id, ct);
        var (send, _, _) = await SegmentAsync(campaign, ct);
        campaign.Launch(send.Count, clock.GetUtcNow());
        foreach (var offer in send) offer.Send(OfferChannel.Campaign, by, clock.GetUtcNow(), campaignId: campaign.Id);
        await SaveAsync(ct);
        return campaign;
    }

    /// <summary>Остановка отзывает ещё не открытые клиентом предложения кампании.</summary>
    public async Task<OfferCampaign> StopAsync(Guid id, CancellationToken ct)
    {
        var campaign = await CampaignAsync(id, ct);
        campaign.Stop(clock.GetUtcNow());
        foreach (var offer in (await offers.ListAsync(500, ct)).Where(o => o.CampaignId == id && o.Status == OfferStatus.Sent)) offer.Withdraw(clock.GetUtcNow());
        await SaveAsync(ct);
        return campaign;
    }

    private async Task<OfferCampaign> CampaignAsync(Guid id, CancellationToken ct) => await offers.FindCampaignAsync(id, ct) ?? throw new NotFoundException("Кампания не найдена");

    private async Task<(List<BankOffer> Send, int Frequency, int Controlled)> SegmentAsync(OfferCampaign campaign, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var all = await offers.ListAsync(500, ct);
        var send = new List<BankOffer>();
        var (frequency, controlled) = (0, 0);
        var sent = all.Where(o => o.SentAt > now.AddDays(-30)).GroupBy(o => o.CompanyInn).ToDictionary(g => g.Key, g => g.Count());
        foreach (var offer in all.Where(o => o.Status == OfferStatus.New && o.ValidUntil > now && (o.PostponedUntil is null || o.PostponedUntil <= now) && campaign.Matches(o)).OrderByDescending(o => o.Priority))
        {
            if (offer.Control) controlled++;
            else if (sent.GetValueOrDefault(offer.CompanyInn) >= OfferPolicy.MaxSentPer30Days) frequency++;
            else
            {
                sent[offer.CompanyInn] = sent.GetValueOrDefault(offer.CompanyInn) + 1;
                send.Add(offer);
            }
        }
        return (send, frequency, controlled);
    }

    // ---------- Измерение ----------

    public async Task<OfferMetrics> MetricsAsync(CancellationToken ct)
    {
        var all = await offers.ListAsync(5_000, ct);
        var appIds = all.Where(o => o.ApplicationId is not null).ToList();
        var apps = new Dictionary<Guid, LoanApplication>();
        var ownLoans = new List<Loan>();
        foreach (var inn in appIds.Select(o => o.CompanyInn).Distinct())
        {
            foreach (var a in await applications.ListByCompanyAsync(inn, ct)) apps[a.Id] = a;
            ownLoans.AddRange(await loans.ListByCompanyAsync(inn, ct));
        }
        var disbursed = ownLoans.ToDictionary(l => l.ApplicationId, l => l.Operations
            .Where(op => op.Kind is LoanOperationKind.Disbursement or LoanOperationKind.Draw).Sum(op => op.Amount));
        bool Approved(BankOffer o) => o.ApplicationId is { } id && apps.TryGetValue(id, out var a)
            && a.History.Any(h => h.To is ApplicationStatus.Approved or ApplicationStatus.CounterOffer);
        FunnelRow Row(string key, IEnumerable<BankOffer> source)
        {
            var rows = source.ToList();
            var days = (from offer in rows
                        where offer.SentAt.HasValue && offer.ApplicationId.HasValue
                        let submitted = apps.GetValueOrDefault(offer.ApplicationId.GetValueOrDefault())?.SubmittedAt
                        where submitted.HasValue
                        select (submitted.GetValueOrDefault() - offer.SentAt.GetValueOrDefault()).TotalDays).Order().ToArray();
            double? median = days.Length == 0 ? null : (days[(days.Length - 1) / 2] + days[days.Length / 2]) / 2;
            return new(key, rows.Count, rows.Count(o => o.SentAt is not null), rows.Count(o => o.ViewedAt is not null), rows.Count(o => o.ApplicationId is not null), rows.Count(Approved),
                rows.Count(o => o.Status == OfferStatus.Disbursed), rows.Where(o => o.Status == OfferStatus.Disbursed && o.ApplicationId.HasValue).Sum(o => disbursed.GetValueOrDefault(o.ApplicationId.GetValueOrDefault())),
                rows.Count(o => o.Status == OfferStatus.Dismissed), median);
        }
        // Эффект — по компаниям: подали ли заявку на предложенный продукт после расчёта. У контрольной группы — те же правила
        var shown = all.Where(o => !o.Control && o.SentAt is not null).GroupBy(o => o.CompanyInn).ToList();
        var held = all.Where(o => o.Control).GroupBy(o => o.CompanyInn).ToList();
        async Task<int> AppliedAsync(IEnumerable<IGrouping<string, BankOffer>> groups)
        {
            var count = 0;
            foreach (var g in groups)
            {
                var company = await applications.ListByCompanyAsync(g.Key, ct);
                if (g.Any(o => company.Any(a => a.Product == o.Product && a.SubmittedAt > o.CreatedAt))) count++;
            }
            return count;
        }
        decimal? shownRate = shown.Count == 0 ? null : (decimal)await AppliedAsync(shown) / shown.Count;
        decimal? controlRate = held.Count == 0 ? null : (decimal)await AppliedAsync(held) / held.Count;
        var enough = shown.Count >= OfferPolicy.MinObservations && held.Count >= OfferPolicy.MinObservations;
        var total = Row("Всего", all);
        var fromOffers = ownLoans.Where(l => appIds.Any(o => o.ApplicationId == l.ApplicationId)).ToList();
        return new OfferMetrics(total,
            [.. all.Where(o => o.Channel is not null).GroupBy(o => o.Channel!.Value).Select(g => Row(g.Key.ToString(), g))],
            [.. all.GroupBy(o => o.Trigger).Select(g => Row(g.Key.ToString(), g))],
            [.. all.GroupBy(o => o.Product).Select(g => Row(ProductCatalog.Get(g.Key).Name, g))],
            [.. all.Where(o => o.DismissReason is not null).GroupBy(o => o.DismissReason!).Select(g => new DismissReason(g.Key, g.Count())).OrderByDescending(r => r.Count)],
            shown.Count, held.Count, shownRate, controlRate, enough ? shownRate - controlRate : null,
            enough ? "Разница долей заявок: показали минус контрольная группа" : $"Данных мало: нужно от {OfferPolicy.MinObservations} компаний в каждой группе (контрольная — {control.Percent}%)",
            total.MedianDaysToApply, fromOffers.Count, fromOffers.Count(l => l.DaysPastDue > 0 || l.Status == LoanStatus.Default));
    }

    // ---------- Общее ----------

    private async Task EnsureFrequencyAsync(string inn, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (await offers.FindPreferenceAsync(inn, ct) is { Enabled: false }) throw new DomainException("Клиент отключил предложения");
        if ((await offers.ListByCompanyAsync(inn, ct)).Count(o => o.SentAt > now.AddDays(-30)) >= OfferPolicy.MaxSentPer30Days)
            throw new DomainException($"Клиент уже получил {OfferPolicy.MaxSentPer30Days} предложения за 30 дней");
    }

    private async Task<BankOffer> OwnAsync(string inn, Guid id, CancellationToken ct)
    {
        var offer = await offers.FindAsync(id, ct);
        // Неотправленное и контрольное клиенту неотличимо от несуществующего
        return offer is { Control: false, SentAt: not null, Channel: OfferChannel.Client or OfferChannel.Campaign } && offer.CompanyInn == new Inn(inn).Value
            ? offer : throw new NotFoundException($"Предложение {id} не найдено");
    }

    private async Task<BankOffer> ChangeOwnAsync(string inn, Guid id, Action<BankOffer> change, CancellationToken ct) => await ChangeAsync(await OwnAsync(inn, id, ct), change, ct);

    private async Task<BankOffer> ChangeAsync(BankOffer offer, Action<BankOffer> change, CancellationToken ct)
    {
        change(offer);
        await SaveAsync(ct);
        return offer;
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        if (!await offers.TrySaveAsync(ct)) throw new StaleVersionException("Предложение в это же время изменили. Обновите страницу");
    }
}
