using AlfaVovremya.Application.Feed;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Application.Backoffice;

public sealed record FeedEventCount(FeedKind ItemKind, FeedEventType Type, int Events, int Companies);

/// <summary>Счётчики журнала ленты для метрик пилота.</summary>
public interface IFeedAnalytics
{
    Task<IReadOnlyList<FeedEventCount>> CountsAsync(DateTimeOffset since, CancellationToken ct);
}

public sealed record FunnelStep(string Title, int Count, double? ConversionFromPrevious);

public sealed record PilotTarget(string Metric, string Target, string Actual, bool? Met);

public sealed record ModelMonitoring(string ModelVersion, string PolicyVersion, int ScoredApplications, double Psi, string PsiStatus, IReadOnlyDictionary<string, int> Grades, double? AverageApprovedPd);

public sealed record PipelineHealth(int InPipeline, int NeedAttention, int ManualQueue, double? MedianMinutesToDecision);

public sealed record PilotMetrics(
    DateTimeOffset Since,
    IReadOnlyList<FunnelStep> RadarFunnel,
    IReadOnlyList<FunnelStep> ApplicationFunnel,
    double? AutoDecisionShare,
    double? ApprovalRate,
    IReadOnlyDictionary<string, int> BySource,
    ModelMonitoring Model,
    PipelineHealth Pipeline,
    IReadOnlyList<PilotTarget> Targets);

/// <summary>
/// Метрики пилота для банка по данным конвейера и журналу ленты: воронка радара (показ → клик → заявка →
/// одобрение → выдача), доля автоматических решений, время до решения, мониторинг модели (PSI против обучения).
/// Цели пилота — из бизнес-модели (docs/business-model.md §Пилот).
/// </summary>
public sealed class PilotMetricsService(ILoanApplicationRepository repository, IFeedAnalytics feed, DecisionEngine engine, TimeProvider clock)
{
    public const int MinScoredForPsi = 30;

    public async Task<PilotMetrics> GetAsync(int days, CancellationToken ct)
    {
        var since = clock.GetUtcNow().AddDays(-Math.Clamp(days, 1, 365));
        var apps = (await repository.ListAsync(null, 5000, ct)).Where(a => a.CreatedAt >= since).ToList();
        var events = await feed.CountsAsync(since, ct);

        int Unique(FeedKind kind, FeedEventType type) => events.Where(e => e.ItemKind == kind && e.Type == type).Sum(e => e.Companies);
        var radarApps = apps.Where(a => a.Source == ApplicationSource.Radar).ToList();
        var radarFunnel = Funnel(
            ("Увидели карточку радара", Unique(FeedKind.Radar, FeedEventType.Impression)),
            ("Нажали «Оформить»", Unique(FeedKind.Radar, FeedEventType.Click)),
            ("Отправили заявку", radarApps.Count),
            ("Одобрено", radarApps.Count(Committed)),
            ("Деньги выданы", radarApps.Count(a => a.Status == ApplicationStatus.Disbursed)));
        var appFunnel = Funnel(
            ("Заявок", apps.Count),
            ("Дошли до решения", apps.Count(a => a.Decision is not null)),
            ("Одобрено (с контрофертой)", apps.Count(Committed)),
            ("Подписано", apps.Count(a => a.Status is ApplicationStatus.Signing or ApplicationStatus.Disbursed)),
            ("Выдано", apps.Count(a => a.Status == ApplicationStatus.Disbursed)));

        var decided = apps.Where(a => a.Decision is not null && a.Status != ApplicationStatus.ManualReview).ToList();
        double? autoShare = decided.Count == 0 ? null : decided.Count(a => a.Decision!.DecidedBy == DecisionMaker.Auto) / (double)decided.Count;
        double? approval = decided.Count == 0 ? null : decided.Count(a => a.Decision!.Outcome is Outcome.Approved or Outcome.CounterOffer) / (double)decided.Count;

        var scored = apps.Where(a => a.Decision is not null && a.Decision.StopFactors.Count == 0).Select(a => a.Decision!.Score).ToList();
        var psi = engine.Model.ScoreDistribution?.Psi(scored) ?? 0;
        var psiStatus = scored.Count < MinScoredForPsi
            ? $"мало заявок (нужно от {MinScoredForPsi}) — PSI не значим"
            : psi < 0.1 ? "стабильно" : psi < 0.25 ? "наблюдать" : "пересмотреть модель";
        var approvedPd = apps.Where(Committed).Select(a => a.Decision!.Pd).ToList();
        var model = new ModelMonitoring(
            engine.Model.Version,
            CreditPolicy.Version,
            scored.Count,
            Math.Round(psi, 3),
            psiStatus,
            apps.Where(a => a.Decision is not null).GroupBy(a => a.Decision!.RiskClass.ToString()).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count()),
            approvedPd.Count == 0 ? null : Math.Round(approvedPd.Average(), 4));

        var minutes = apps
            .Select(a => (a.CreatedAt, Decided: a.History.FirstOrDefault(h => h.To is ApplicationStatus.Approved or ApplicationStatus.CounterOffer or ApplicationStatus.Rejected or ApplicationStatus.ManualReview)?.At))
            .Where(x => x.Decided is not null)
            .Select(x => (x.Decided!.Value - x.CreatedAt).TotalMinutes)
            .OrderBy(m => m)
            .ToList();
        double? median = minutes.Count == 0 ? null : Math.Round(minutes[minutes.Count / 2], 1);
        var pipeline = new PipelineHealth(
            apps.Count(a => a.IsInPipeline),
            apps.Count(a => a.PipelineIssue is not null && a.IsInPipeline),
            apps.Count(a => a.Status == ApplicationStatus.ManualReview),
            median);

        var radarConversion = radarFunnel[0].Count == 0 ? (double?)null : radarApps.Count(Committed) / (double)radarFunnel[0].Count;
        var targets = new List<PilotTarget>
        {
            new("Конверсия карточки радара в одобренный лимит", "≥ 8%", Pct(radarConversion), radarConversion is null ? null : radarConversion >= 0.08),
            new("Доля автоматических решений", "≥ 70%", Pct(autoShare), autoShare is null ? null : autoShare >= 0.7),
            new("Медиана времени до решения", "≤ 5 мин", median is null ? "—" : $"{median} мин", median is null ? null : median <= 5),
            new("Стабильность модели (PSI)", "< 0,1", scored.Count < MinScoredForPsi ? "мало данных" : psi.ToString("0.000"), scored.Count < MinScoredForPsi ? null : psi < 0.1),
            new("Ранняя просрочка 30+ на 3-м месяце (FPD)", "≤ 1,5%", "появится через 3 мес. после первых выдач", null),
        };

        var bySource = apps.GroupBy(a => a.Source.ToString()).ToDictionary(g => g.Key, g => g.Count());
        return new PilotMetrics(since, radarFunnel, appFunnel, Round(autoShare), Round(approval), bySource, model, pipeline, targets);
    }

    private static bool Committed(LoanApplication a) =>
        a.Status is ApplicationStatus.Approved or ApplicationStatus.CounterOffer or ApplicationStatus.OfferAccepted or ApplicationStatus.Signing or ApplicationStatus.Disbursed;

    private static IReadOnlyList<FunnelStep> Funnel(params (string Title, int Count)[] steps) =>
        steps.Select((s, i) => new FunnelStep(s.Title, s.Count, i == 0 || steps[i - 1].Count == 0 ? null : Math.Round(s.Count / (double)steps[i - 1].Count, 3))).ToList();

    private static double? Round(double? v) => v is null ? null : Math.Round(v.Value, 3);

    private static string Pct(double? v) => v is null ? "—" : (v.Value * 100).ToString("0.#") + "%";
}
