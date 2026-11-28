using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Feed;
using AlfaVovremya.Application.Lending;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Application.Metrics;

/// <summary>
/// Воронка канала: показ → клик → начал заявку → заявка → решение → одобрено → выдано.
/// Shown и Clicked есть только у канала с карточкой в ленте (радар); у остальных каналов — null.
/// Started — открыл форму заявки (уникально за день по компании); Sent — из них отправили заявку того же канала в тот же день;
/// StartToSent — доходимость «начал → отправил». Заявки без события START (демо-данные, API) в доходимость не входят.
/// </summary>
public sealed record SourceFunnel(
    ApplicationSource Source,
    string Title,
    int? Shown,
    int? Clicked,
    int Applications,
    int Decided,
    int Approved,
    int Disbursed,
    int Started,
    int Sent,
    double? StartToSent);

/// <summary>Время от подачи до решения (одобрение, контроферта или отказ), в секундах.</summary>
public sealed record DecisionTiming(int Count, double? MedianSeconds, double? P90Seconds);

public sealed record DecisionStats(
    int Decided,
    int Auto,
    double? AutoShare,
    int Approved,
    int CounterOffers,
    int Rejected,
    double? ApprovalRate,
    DecisionTiming Time,
    DecisionTiming AutoTime,
    DecisionTiming ManualTime,
    int ManualReviewed = 0,
    double? ManualShareOfSubmitted = null);

public sealed record ReasonCount(string Reason, int Count);

public sealed record CardStats(string CardId, string Title, int Shown, int Clicked, int Dismissed, int Applications);

public sealed record FeedStats(int Shown, int Clicked, int Dismissed, int Applications, double? ClickRate, IReadOnlyList<CardStats> Cards);

/// <summary>Заявка, которая требует внимания: ждёт аналитика или клиента, или застряла в конвейере.</summary>
public sealed record AttentionItem(Guid Id, string Number, ApplicationStatus Status, string Why, double MinutesInStatus);

public sealed record AttentionStats(int ManualReview, int NeedInfo, int Stuck, IReadOnlyList<AttentionItem> Items);

public enum ModelStabilityLevel
{
    /// <summary>Заявок со скорингом ещё нет.</summary>
    NoData,
    /// <summary>Заявок меньше <see cref="PilotMetricsService.MinPsiSample"/>: PSI — только ориентир, светофора нет.</summary>
    InsufficientData,
    /// <summary>PSI меньше 0,1.</summary>
    Stable,
    /// <summary>PSI 0,1–0,25: наблюдать.</summary>
    Watch,
    /// <summary>PSI больше 0,25: модель пора пересматривать.</summary>
    Review,
}

/// <summary>
/// Стабильность скоркарты: PSI баллов заявок за окно против распределения на обучении.
/// SmallSample — заявок меньше <see cref="PilotMetricsService.MinPsiSample"/>, PSI ориентировочный.
/// </summary>
public sealed record ModelStability(string ModelVersion, int WindowDays, int Scored, double? Psi, ModelStabilityLevel Level, bool SmallSample);

/// <summary>Средняя ставка одобренных заявок канала (взвешенная по сумме); null — одобрений нет.</summary>
public sealed record ChannelRate(ApplicationSource Source, string Title, int Approved, decimal? AverageRate);

/// <summary>
/// Загрузка выданных лимитов овердрафта. По демо-данным — из прогноза остатка компании на 60 дней:
/// DaysInMinusShare — доля дней в минусе (лимит в ходу), AverageUsage — средняя доля лимита, закрывающая минус.
/// </summary>
public sealed record OverdraftUsage(int Limits, decimal LimitVolume, double? DaysInMinusShare, double? AverageUsage);

/// <summary>Деньги пилота: объём одобрений (сумма оферт) и выдач, ставка по каналам, загрузка лимитов овердрафта.</summary>
public sealed record MoneyStats(decimal ApprovedVolume, decimal DisbursedVolume, IReadOnlyList<ChannelRate> Rates, OverdraftUsage Overdraft);

/// <summary>
/// Дополнительность радара: доля компаний, взявших овердрафт (приняли оферту) после того, как увидели карточку,
/// против контрольной группы, которой карточку не показали. Uplift — разница долей.
/// </summary>
public sealed record ControlGroupStats(
    int HoldoutPercent,
    int ShownCompanies,
    int ShownTook,
    double? ShownRate,
    int HoldoutCompanies,
    int HoldoutTook,
    double? HoldoutRate,
    double? Uplift);

public sealed record TrancheAdviceStats(int Shown, int Applied, int Changed, int Declined, decimal? AverageBenefit,
    IReadOnlyList<ReasonCount> DeclineReasons);

public sealed record PilotMetrics(
    DateTimeOffset GeneratedAt,
    int Applications,
    IReadOnlyList<SourceFunnel> Funnels,
    FeedStats Feed,
    DecisionStats Decisions,
    IReadOnlyList<ReasonCount> RejectionReasons,
    AttentionStats Attention,
    ModelStability Model,
    MoneyStats Money,
    ControlGroupStats ControlGroup,
    AgentChannelStats AgentChannel,
    TrancheAdviceStats TrancheAdvice);

/// <summary>
/// Метрики пилота для банка — только из данных конвейера и событий ленты, без хардкода.
/// Показы и клики считаем уникальными за день по компании и карточке: повторная отрисовка ленты — не новый показ.
/// </summary>
public sealed class PilotMetricsService(
    ILoanApplicationRepository applications,
    IFeedRepository feed,
    TimeProvider clock,
    ILoanRepository loans,
    IBorrowerDataGateway? gateway = null,
    CashflowForecaster? forecaster = null,
    RadarControlGroup? control = null,
    IAgentRepository? agents = null)
{
    /// <summary>Сколько заявок берём в расчёт. Для пилота достаточно; на проде — витрина в DWH.</summary>
    public const int MaxApplications = 10_000;

    /// <summary>Автоматический шаг конвейера дольше этого — заявка «застряла» (повторы источников, dead letter).</summary>
    public static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(5);

    /// <summary>Окно для PSI: свежий поток заявок, а не вся история пилота.</summary>
    public const int PsiWindowDays = 30;

    /// <summary>Меньше заявок — PSI по децилям шумный, показываем как ориентир.</summary>
    public const int MinPsiSample = 30;

    private static readonly ApplicationStatus[] DecisionStatuses = [ApplicationStatus.Approved, ApplicationStatus.CounterOffer, ApplicationStatus.Rejected];

    private static readonly ApplicationSource[] Sources = [ApplicationSource.Radar, ApplicationSource.Manual, ApplicationSource.Simulator, ApplicationSource.BankOffer];

    /// <summary>Код события START для канала: start-radar, start-manual, start-simulator.</summary>
    public static string StartCardId(ApplicationSource source) => $"start-{source.ToString().ToLowerInvariant()}";

    public static readonly IReadOnlySet<string> StartCardIds = Sources.Select(StartCardId).ToHashSet(StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<ApplicationSource, string> SourceTitle = new Dictionary<ApplicationSource, string>
    {
        [ApplicationSource.Radar] = "Радар в ленте",
        [ApplicationSource.Manual] = "Каталог и подбор",
        [ApplicationSource.Simulator] = "Калькулятор",
        [ApplicationSource.BankOffer] = "Предложение банка",
    };

    public async Task<PilotMetrics> CollectAsync(CancellationToken ct)
    {
        var apps = await applications.ListAsync(null, MaxApplications, ct);
        var agentApps = await applications.ListAgentChannelAsync(MaxApplications, ct);
        var issuedIds = apps.Concat(agentApps).Where(a => a.Status == ApplicationStatus.Disbursed).Select(a => a.Id).Distinct().ToArray();
        var disbursements = await loans.DisbursementsAsync(issuedIds, ct);
        var events = await feed.ListEventsAsync(ct);
        var cards = (await feed.ListCardsAsync(ct)).ToDictionary(c => c.Id, c => c.Title);
        var now = clock.GetUtcNow();
        return new PilotMetrics(
            now,
            apps.Count,
            Funnels(apps, events),
            FeedStatsOf(events, cards),
            Decisions(apps),
            RejectionReasons(apps),
            Attention(apps, now),
            Stability(apps, now, ScorecardModel.Embedded),
            Money(apps, await OverdraftForecastsAsync(apps, ct), disbursements),
            ControlGroupOf(apps, events, control?.Percent ?? RadarControlGroup.DefaultPercent),
            AgentChannelMetrics.Of(agentApps, agents is null ? [] : await agents.ListCommissionsAsync(null, ct), disbursements),
            TrancheAdviceOf(events, apps.Select(a => a.TrancheAdvice).OfType<TrancheAdviceRecord>()));
    }

    /// <summary>Статусы после того, как клиент принял оферту: «взял» кредит.</summary>
    private static readonly ApplicationStatus[] TakenStatuses = [ApplicationStatus.OfferAccepted, ApplicationStatus.Signing, ApplicationStatus.Disbursed];

    /// <summary>Когда заявка ушла в банк: подготовка черновика агентом — не время рассмотрения.</summary>
    private static DateTimeOffset SentAt(LoanApplication a) => a.SubmittedAt ?? a.CreatedAt;

    private static bool Approved(LoanApplication a) => a.History.Any(h => h.To is ApplicationStatus.Approved or ApplicationStatus.CounterOffer);

    public static MoneyStats Money(IReadOnlyList<LoanApplication> apps, IReadOnlyList<(decimal Limit, CashflowForecast Forecast)> overdrafts, IReadOnlyDictionary<Guid, decimal> disbursements)
    {
        var approved = apps.Where(a => Approved(a) && a.Decision?.Offer is not null).ToList();
        var rates = new[] { ApplicationSource.Radar, ApplicationSource.Manual, ApplicationSource.Simulator }.Select(source =>
        {
            var offers = approved.Where(a => a.Source == source && a.Channel == ApplicationChannel.Direct).Select(a => a.Decision!.Offer!).ToList();
            var volume = offers.Sum(o => o.Amount);
            return new ChannelRate(source, SourceTitle[source], offers.Count, volume == 0 ? null : Math.Round(offers.Sum(o => o.Rate * o.Amount) / volume, 4));
        }).ToList();
        return new MoneyStats(
            approved.Sum(a => a.Decision!.Offer!.Amount),
            approved.Where(a => a.Status == ApplicationStatus.Disbursed).Sum(a => disbursements.GetValueOrDefault(a.Id)),
            rates,
            Usage(overdrafts));
    }

    public static OverdraftUsage Usage(IReadOnlyList<(decimal Limit, CashflowForecast Forecast)> overdrafts)
    {
        var used = overdrafts.Where(o => o.Limit > 0 && o.Forecast.Forecast.Count > 0).ToList();
        if (used.Count == 0) return new OverdraftUsage(0, 0, null, null);
        var daysInMinus = used.Average(o => o.Forecast.Forecast.Count(p => p.Balance < 0) / (double)o.Forecast.Forecast.Count);
        var usage = used.Average(o => o.Forecast.Forecast.Average(p => (double)(Math.Min(o.Limit, Math.Max(0, -p.Balance)) / o.Limit)));
        return new OverdraftUsage(used.Count, used.Sum(o => o.Limit), Math.Round(daysInMinus, 4), Math.Round(usage, 4));
    }

    public static ControlGroupStats ControlGroupOf(IReadOnlyList<LoanApplication> apps, IReadOnlyList<FeedEvent> events, int percent)
    {
        // Первое касание компании: показ карточки радара или отметка «показали бы» в контрольной группе
        DateTimeOffset? FirstTouch(string inn, FeedEventKind kind) =>
            events.Where(e => e.CompanyInn == inn && e.CardId == FeedService.RadarCardId && e.Kind == kind).Min(e => (DateTimeOffset?)e.At);
        (int Companies, int Took) Group(FeedEventKind kind)
        {
            var companies = events.Where(e => e.CardId == FeedService.RadarCardId && e.Kind == kind).Select(e => e.CompanyInn).Distinct().ToList();
            var took = companies.Count(inn => apps.Any(a =>
                a.CompanyInn == inn && a.Product == ProductCode.Overdraft && SentAt(a) >= FirstTouch(inn, kind)
                && a.History.Any(h => TakenStatuses.Contains(h.To))));
            return (companies.Count, took);
        }
        var shown = Group(FeedEventKind.Impression);
        var holdout = Group(FeedEventKind.Holdout);
        var shownRate = Share(shown.Took, shown.Companies);
        var holdoutRate = Share(holdout.Took, holdout.Companies);
        return new ControlGroupStats(percent, shown.Companies, shown.Took, shownRate, holdout.Companies, holdout.Took, holdoutRate,
            shownRate is { } a && holdoutRate is { } b ? Math.Round(a - b, 4) : null);
    }

    /// <summary>Прогноз остатка для каждого выданного овердрафта: на демо-стенде загрузку лимита показывает прогноз.</summary>
    private async Task<IReadOnlyList<(decimal Limit, CashflowForecast Forecast)>> OverdraftForecastsAsync(IReadOnlyList<LoanApplication> apps, CancellationToken ct)
    {
        if (gateway is null || forecaster is null) return [];
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var result = new List<(decimal, CashflowForecast)>();
        foreach (var a in apps.Where(a => a.Product == ProductCode.Overdraft && a.Status == ApplicationStatus.Disbursed && a.Decision?.Offer is not null))
        {
            try
            {
                if (await gateway.FindRegistrationAsync(a.CompanyInn, ct) is not { } company) continue;
                var account = await gateway.GetAccountProfileAsync(company.Inn, ct);
                result.Add((a.Decision!.Offer!.Amount, forecaster.Build(company.Inn, company.Industry, account, today)));
            }
            catch (ExternalSourceUnavailableException)
            {
                // РКО не ответил — эту компанию в загрузке лимитов пропускаем, остальные метрики считаются
            }
        }
        return result;
    }

    public static IReadOnlyList<SourceFunnel> Funnels(IReadOnlyList<LoanApplication> apps, IReadOnlyList<FeedEvent> events)
    {
        var radarShown = UniqueDaily(events, FeedEventKind.Impression, FeedService.RadarCardId);
        var radarClicked = UniqueDaily(events, FeedEventKind.Click, FeedService.RadarCardId);
        return [.. Sources.Select(source =>
        {
            // Заявки агентов — отдельный канал (A14): в воронку самостоятельных клиентов не входят
            var mine = apps.Where(a => a.Source == source && a.Channel == ApplicationChannel.Direct).ToList();
            var radar = source == ApplicationSource.Radar;
            var sentDays = mine.Select(a => (a.CompanyInn, Day: DateOnly.FromDateTime(SentAt(a).UtcDateTime))).ToHashSet();
            var started = events
                .Where(e => e.Kind == FeedEventKind.Start && e.CardId == StartCardId(source))
                .Select(e => (e.CompanyInn, Day: DateOnly.FromDateTime(e.At.UtcDateTime)))
                .Distinct()
                .ToList();
            var sent = started.Count(sentDays.Contains);
            return new SourceFunnel(
                source,
                SourceTitle[source],
                radar ? radarShown : null,
                radar ? radarClicked : null,
                mine.Count,
                mine.Count(a => DecidedAt(a) is not null),
                mine.Count(a => a.History.Any(h => h.To is ApplicationStatus.Approved or ApplicationStatus.CounterOffer)),
                mine.Count(a => a.Status == ApplicationStatus.Disbursed),
                started.Count,
                sent,
                Share(sent, started.Count));
        })];
    }

    public static TrancheAdviceStats TrancheAdviceOf(IEnumerable<FeedEvent> events, IEnumerable<TrancheAdviceRecord> submitted)
    {
        var shown = events.Where(e => e.Kind == FeedEventKind.TrancheAdviceShown).DistinctBy(e => (e.CompanyInn, e.CardId)).Count();
        var records = submitted.ToList();
        var declined = records.Where(r => r.Choice == TrancheAdviceChoice.Declined).ToList();
        var reasons = declined.GroupBy(r => string.IsNullOrWhiteSpace(r.Reason) ? "Причина не указана" : r.Reason.Trim())
            .Select(g => new ReasonCount(g.Key, g.Count())).OrderByDescending(r => r.Count).ThenBy(r => r.Reason, StringComparer.Ordinal).ToList();
        return new(shown, records.Count(r => r.Choice == TrancheAdviceChoice.Applied), records.Count(r => r.Choice == TrancheAdviceChoice.Changed),
            declined.Count, records.Select(r => (decimal?)r.Benefit).Average(), reasons);
    }

    public static FeedStats FeedStatsOf(IReadOnlyList<FeedEvent> events, IReadOnlyDictionary<string, string> titles)
    {
        // Начало заявки — событие воронки, а не карточки ленты
        events = [.. events.Where(e => e.Kind is not (FeedEventKind.Start or FeedEventKind.TrancheAdviceShown))];
        var shown = UniqueDaily(events, FeedEventKind.Impression, null);
        var clicked = UniqueDaily(events, FeedEventKind.Click, null);
        var cards = events
            .GroupBy(e => CardGroup(e.CardId))
            .Select(g => new CardStats(
                g.Key,
                CardTitle(g.Key, titles),
                UniqueDaily(g.ToList(), FeedEventKind.Impression, null),
                UniqueDaily(g.ToList(), FeedEventKind.Click, null),
                g.Count(e => e.Kind == FeedEventKind.Dismiss),
                g.Where(e => e.Kind == FeedEventKind.Apply).Select(e => e.ApplicationId).Distinct().Count()))
            .OrderByDescending(c => c.Shown)
            .ThenBy(c => c.CardId, StringComparer.Ordinal)
            .ToList();
        return new FeedStats(
            shown,
            clicked,
            events.Count(e => e.Kind == FeedEventKind.Dismiss),
            events.Where(e => e.Kind == FeedEventKind.Apply).Select(e => e.ApplicationId).Distinct().Count(),
            shown == 0 ? null : (double)clicked / shown,
            cards);
    }

    public static DecisionStats Decisions(IReadOnlyList<LoanApplication> apps)
    {
        var decided = apps.Select(a => (App: a, At: DecidedAt(a))).Where(x => x.At is not null).ToList();
        var auto = decided.Where(x => x.App.Decision?.DecidedBy == DecisionMaker.Auto).ToList();
        var manual = decided.Where(x => x.App.Decision?.DecidedBy == DecisionMaker.Underwriter).ToList();
        var outcome = decided.Select(x => x.App.History.First(h => DecisionStatuses.Contains(h.To)).To).ToList();
        var approved = outcome.Count(s => s == ApplicationStatus.Approved);
        var counter = outcome.Count(s => s == ApplicationStatus.CounterOffer);
        var manualReviewed = apps.Count(a => a.History.Any(h => h.To == ApplicationStatus.ManualReview));
        return new DecisionStats(
            decided.Count,
            auto.Count,
            Share(auto.Count, decided.Count),
            approved,
            counter,
            outcome.Count(s => s == ApplicationStatus.Rejected),
            Share(approved + counter, decided.Count),
            Timing(decided),
            Timing(auto),
            Timing(manual),
            manualReviewed,
            // Доля ручного разбора — от поданных заявок, как в бизнес-модели (нагрузка на аналитиков)
            Share(manualReviewed, apps.Count));
    }

    /// <summary>Отказы по причинам: стоп-фактор, а если его нет — самая весомая отрицательная причина скоркарты.</summary>
    public static IReadOnlyList<ReasonCount> RejectionReasons(IReadOnlyList<LoanApplication> apps) =>
        apps
            .Where(a => a.Status == ApplicationStatus.Rejected && a.Decision is not null)
            .Select(a => a.Decision!.StopFactors.FirstOrDefault()
                ?? a.Decision.Reasons.Where(r => r.Points < 0).OrderBy(r => r.Points).Select(r => r.Text).FirstOrDefault()
                ?? "Решение андеррайтера")
            .GroupBy(r => r)
            .Select(g => new ReasonCount(g.Key, g.Count()))
            .OrderByDescending(r => r.Count)
            .ThenBy(r => r.Reason, StringComparer.Ordinal)
            .ToList();

    public static AttentionStats Attention(IReadOnlyList<LoanApplication> apps, DateTimeOffset now)
    {
        var items = new List<AttentionItem>();
        foreach (var a in apps)
        {
            var minutes = (now - a.UpdatedAt).TotalMinutes;
            var why = a.Status switch
            {
                ApplicationStatus.ManualReview => "Ждёт решения аналитика",
                ApplicationStatus.NeedInfo => "Ждёт документы клиента",
                _ when a.IsStalled => $"Конвейер остановлен: {a.StallReason}",
                _ when StatusTransitions.Automatic.Contains(a.Status) && now - a.UpdatedAt > StuckAfter =>
                    a.EnrichmentAttempts > 0 ? $"Конвейер повторяет запросы к источникам ({a.EnrichmentAttempts})" : "Конвейер не двигает заявку",
                _ => null,
            };
            if (why is not null) items.Add(new AttentionItem(a.Id, $"A-{a.Number}", a.Status, why, Math.Round(minutes, 1)));
        }
        return new AttentionStats(
            items.Count(i => i.Status == ApplicationStatus.ManualReview),
            items.Count(i => i.Status == ApplicationStatus.NeedInfo),
            items.Count(i => StatusTransitions.Automatic.Contains(i.Status)),
            items.OrderByDescending(i => i.MinutesInStatus).Take(20).ToList());
    }

    /// <summary>PSI баллов заявок, прошедших скоринг за последние 30 дней: меньше 0,1 — стабильно, 0,1–0,25 — наблюдать, больше — пересмотреть.</summary>
    public static ModelStability Stability(IReadOnlyList<LoanApplication> apps, DateTimeOffset now, ScorecardModel model)
    {
        var scores = apps
            .Where(a => SentAt(a) >= now.AddDays(-PsiWindowDays) && a.Decision is not null && a.History.Any(h => h.From == ApplicationStatus.Scoring))
            .Select(a => a.Decision!.Score)
            .ToList();
        if (scores.Count == 0 || model.ScoreDistribution is not { } reference)
            return new ModelStability(model.Version, PsiWindowDays, scores.Count, null, ModelStabilityLevel.NoData, true);
        var psi = reference.Psi(scores);
        var level = psi switch
        {
            _ when scores.Count < MinPsiSample => ModelStabilityLevel.InsufficientData,
            < 0.1 => ModelStabilityLevel.Stable,
            <= 0.25 => ModelStabilityLevel.Watch,
            _ => ModelStabilityLevel.Review,
        };
        return new ModelStability(model.Version, PsiWindowDays, scores.Count, psi, level, scores.Count < MinPsiSample);
    }

    /// <summary>Когда заявка впервые получила решение: одобрение, контроферта или отказ.</summary>
    public static DateTimeOffset? DecidedAt(LoanApplication a) =>
        a.History.Where(h => DecisionStatuses.Contains(h.To)).OrderBy(h => h.At).Select(h => (DateTimeOffset?)h.At).FirstOrDefault();

    private static DecisionTiming Timing(IReadOnlyList<(LoanApplication App, DateTimeOffset? At)> decided)
    {
        return TimingOf(decided.Select(x => (x.At!.Value - SentAt(x.App)).TotalSeconds));
    }

    internal static DecisionTiming TimingOf(IEnumerable<double> durations)
    {
        var seconds = durations.Order().ToList();
        return new DecisionTiming(seconds.Count, Percentile(seconds, 0.5), Percentile(seconds, 0.9));
    }

    /// <summary>Перцентиль с линейной интерполяцией (как PERCENTILE_CONT в Postgres).</summary>
    public static double? Percentile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0) return null;
        var rank = p * (sorted.Count - 1);
        var lo = (int)Math.Floor(rank);
        var hi = (int)Math.Ceiling(rank);
        return Math.Round(sorted[lo] + (sorted[hi] - sorted[lo]) * (rank - lo), 1);
    }

    internal static double? Share(int part, int total) => total == 0 ? null : Math.Round((double)part / total, 4);

    private static int UniqueDaily(IReadOnlyList<FeedEvent> events, FeedEventKind kind, string? cardId) =>
        events
            .Where(e => e.Kind == kind && (cardId is null || e.CardId == cardId))
            .Select(e => (e.CompanyInn, e.CardId, Day: DateOnly.FromDateTime(e.At.UtcDateTime)))
            .Distinct()
            .Count();

    /// <summary>Карточки статусов уникальны для каждой заявки — в метриках они одна строка.</summary>
    private static string CardGroup(string cardId) => cardId.StartsWith("status-", StringComparison.Ordinal) ? "status" : cardId;

    private static string CardTitle(string id, IReadOnlyDictionary<string, string> titles) => id switch
    {
        FeedService.RadarCardId => "Радар: овердрафт под кассовый разрыв",
        FeedService.StructuralCardId => "Радар: структурный отток (совет)",
        "status" => "Статусы заявок",
        _ => titles.GetValueOrDefault(id, id),
    };
}
