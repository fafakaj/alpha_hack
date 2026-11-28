using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Feed;
using AlfaVovremya.Application.Metrics;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlfaVovremya.Application.Tests;

public class PilotMetricsTests
{
    private readonly FixedTimeProvider _clock = new();
    private readonly InMemoryApplicationRepository _applications = new();
    private readonly InMemoryFeedRepository _feed = new();
    private readonly LoanApplicationService _service;
    private readonly PipelineProcessor _pipeline;
    private readonly PilotMetricsService _sut;

    public PilotMetricsTests()
    {
        var gateway = new FakeBorrowerGateway(_clock);
        _service = new LoanApplicationService(_applications, gateway, new DocumentPolicy(), _clock);
        _pipeline = new PipelineProcessor(_applications, gateway, new DecisionEngine(), _clock, NullLogger<PipelineProcessor>.Instance);
        _sut = new PilotMetricsService(_applications, _feed, _clock, _applications.Loans, gateway, new CashflowForecaster(), new RadarControlGroup());
    }

    /// <summary>Заявка до решения конвейера; одобрение или контроферту клиент принимает — «взял».</summary>
    private async Task<LoanApplication> TakeAsync(string persona, ProductCode product, decimal amount, int term, ApplicationSource source, bool accept)
    {
        var app = await SubmitAsync(persona, product, amount, term, source);
        await RunPipelineAsync(app.Id, TimeSpan.FromSeconds(2));
        if (accept) await _service.AcceptOfferAsync(app.Id, "Клиент", CancellationToken.None);
        return app;
    }

    private static string Inn(string persona) => SeedPersonas.Get(persona).Inn;

    private Task<LoanApplication> SubmitAsync(string persona, ProductCode product, decimal amount, int term, ApplicationSource source) =>
        _service.SubmitAsync(Inn(persona),
            new SubmitApplicationCommand(product, amount, term, "Тест", product == ProductCode.Secured, false, new ConsentSet(true, true, true), source,
                // Залог под 55 млн: недвижимость за 95 млн (LTV 70% — до 66,5 млн), как у завода в демо-данных
                product == ProductCode.Secured ? new Pledge(CollateralType.RealEstate, 95_000_000m) : null),
            "Клиент", null, CancellationToken.None);

    /// <summary>Шаги конвейера идут с паузой: время до решения в метриках не нулевое.</summary>
    private async Task RunPipelineAsync(Guid id, TimeSpan step)
    {
        for (var i = 0; i < 10; i++)
        {
            _clock.Now += step;
            if (await _pipeline.AdvanceAsync(id, CancellationToken.None) is not StepResult.Advanced) return;
        }
    }

    private void Event(string persona, string card, FeedEventKind kind, Guid? applicationId = null) =>
        _feed.AddEvents([new FeedEvent(Inn(persona), card, kind, applicationId, _clock.GetUtcNow())]);

    [Fact]
    public async Task J2_R20_Count_visible_advice_and_choices_on_submitted_applications()
    {
        var none = await _sut.CollectAsync(CancellationToken.None);
        Assert.Null(none.TrancheAdvice.AverageBenefit);
        Event("logistics", "first-impression", FeedEventKind.TrancheAdviceShown);
        Event("logistics", "first-impression", FeedEventKind.TrancheAdviceShown);
        Event("logistics", "second-impression", FeedEventKind.TrancheAdviceShown);
        Event("coffee", "regular-card", FeedEventKind.Impression);
        var author = new Author("Клиент", ActorRole.Client);
        foreach (var (persona, choice, benefit, reason) in new (string, TrancheAdviceChoice, decimal, string?)[]
        {
            ("logistics", TrancheAdviceChoice.Applied, 120m, null), ("factory", TrancheAdviceChoice.Changed, 60m, null),
            ("retail", TrancheAdviceChoice.Declined, 0m, "Оплата сразу"), ("coffee", TrancheAdviceChoice.Declined, 20m, null),
        })
        {
            var app = await SubmitAsync(persona, ProductCode.Growth, 10_000_000m, 36, ApplicationSource.Manual);
            app.RecordTrancheAdvice(new(TrancheAdvice.Parts, benefit, choice, reason), author, _clock.GetUtcNow());
            await _applications.SaveChangesAsync(CancellationToken.None);
        }
        var metrics = await _sut.CollectAsync(CancellationToken.None);
        var stats = metrics.TrancheAdvice;
        Assert.Equal((2, 1, 1, 2, 50m), (stats.Shown, stats.Applied, stats.Changed, stats.Declined, stats.AverageBenefit));
        Assert.Contains(new ReasonCount("Оплата сразу", 1), stats.DeclineReasons);
        Assert.Contains(new ReasonCount("Причина не указана", 1), stats.DeclineReasons);
        Assert.Equal(1, metrics.Feed.Shown);
        Assert.Single(metrics.Feed.Cards);
    }

    [Fact]
    public async Task Pilot_metrics_come_from_pipeline_and_feed_events()
    {
        // Радар: два показа в один день — один показ; клик; заявка из карточки до выдачи
        Event("coffee", "radar", FeedEventKind.Impression);
        Event("coffee", "radar", FeedEventKind.Impression);
        Event("coffee", "n-horeca-winter", FeedEventKind.Impression);
        Event("coffee", "radar", FeedEventKind.Click);
        var radar = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12, ApplicationSource.Radar);
        Event("coffee", "radar", FeedEventKind.Apply, radar.Id);
        await RunPipelineAsync(radar.Id, TimeSpan.FromSeconds(2));
        await _service.AcceptOfferAsync(radar.Id, "Клиент", CancellationToken.None);
        await _service.SignAsync(radar.Id, "Клиент", CancellationToken.None);
        await RunPipelineAsync(radar.Id, TimeSpan.FromSeconds(2));
        Assert.Equal(ApplicationStatus.Disbursed, radar.Status);

        // Каталог: клиент другого банка — ждёт выписку
        var retail = await SubmitAsync("retail", ProductCode.Express, 1_000_000, 24, ApplicationSource.Manual);
        await RunPipelineAsync(retail.Id, TimeSpan.FromSeconds(2));
        Assert.Equal(ApplicationStatus.NeedInfo, retail.Status);

        // Залоговый кредит — всегда к аналитику; аналитик отказывает через час
        var factory = await SubmitAsync("factory", ProductCode.Secured, 55_000_000, 120, ApplicationSource.Manual);
        await RunPipelineAsync(factory.Id, TimeSpan.FromSeconds(2));
        Assert.Equal(ApplicationStatus.ManualReview, factory.Status);
        _clock.Now += TimeSpan.FromHours(1);
        await _service.DecideAsync(factory.Id, UnderwriterVerdict.Reject, "Андеррайтер Тест", "Залог не покрывает сумму", CancellationToken.None);

        var m = await _sut.CollectAsync(CancellationToken.None);

        Assert.Equal(3, m.Applications);
        var radarFunnel = Assert.Single(m.Funnels, f => f.Source == ApplicationSource.Radar);
        Assert.Equal((1, 1, 1, 1, 1, 1), (radarFunnel.Shown, radarFunnel.Clicked, radarFunnel.Applications, radarFunnel.Decided, radarFunnel.Approved, radarFunnel.Disbursed));
        var catalog = Assert.Single(m.Funnels, f => f.Source == ApplicationSource.Manual);
        Assert.Null(catalog.Shown);
        Assert.Equal((2, 1, 0, 0), (catalog.Applications, catalog.Decided, catalog.Approved, catalog.Disbursed));

        Assert.Equal((2, 1, 1, 1), (m.Feed.Shown, m.Feed.Clicked, m.Feed.Applications, m.Feed.Cards.Single(c => c.CardId == "radar").Applications));
        Assert.Equal("Кофейни: в ноябре выручка в среднем падает на 10–15%", m.Feed.Cards.Single(c => c.CardId == "n-horeca-winter").Title);
        Assert.Equal(0.5, m.Feed.ClickRate);

        Assert.Equal((2, 1, 0.5, 1, 1), (m.Decisions.Decided, m.Decisions.Auto, m.Decisions.AutoShare!.Value, m.Decisions.Approved, m.Decisions.Rejected));
        Assert.Equal(0.5, m.Decisions.ApprovalRate);
        Assert.True(m.Decisions.AutoTime.MedianSeconds is > 0 and < 60, "автоматическое решение — секунды");
        Assert.True(m.Decisions.ManualTime.MedianSeconds > 3600, "ручное — после часа у аналитика");
        Assert.Equal(1, m.RejectionReasons.Sum(r => r.Count));

        Assert.Equal((0, 1, 0), (m.Attention.ManualReview, m.Attention.NeedInfo, m.Attention.Stuck));
        // PSI — по баллам заявок, прошедших скоринг (радар и завод; розница ждёт выписку)
        Assert.Equal((ScorecardModel.Embedded.Version, 2, true), (m.Model.ModelVersion, m.Model.Scored, m.Model.SmallSample));
        Assert.NotNull(m.Model.Psi);
        Assert.Equal(retail.Id, Assert.Single(m.Attention.Items).Id);
    }

    [Fact]
    public async Task Money_metrics_and_manual_share_of_submitted()
    {
        var radar = await TakeAsync("coffee", ProductCode.Overdraft, 450_000, 12, ApplicationSource.Radar, accept: true);
        await _service.SignAsync(radar.Id, "Клиент", CancellationToken.None);
        await RunPipelineAsync(radar.Id, TimeSpan.FromSeconds(2));
        Assert.Equal(ApplicationStatus.Disbursed, radar.Status);
        var factory = await TakeAsync("factory", ProductCode.Secured, 55_000_000, 120, ApplicationSource.Manual, accept: false);
        Assert.Equal(ApplicationStatus.ManualReview, factory.Status);

        var m = await _sut.CollectAsync(CancellationToken.None);

        // Доля ручного разбора — от поданных заявок, а не от решённых
        Assert.Equal((1, 0.5), (m.Decisions.ManualReviewed, m.Decisions.ManualShareOfSubmitted!.Value));
        var offer = radar.Decision!.Offer!;
        Assert.Equal((offer.Amount, 0m), (m.Money.ApprovedVolume, m.Money.DisbursedVolume));
        var loan = Assert.Single(await _applications.Loans.ListByCompanyAsync(radar.CompanyInn, CancellationToken.None));
        var borrower = new LoanActor("Клиент", ActorRole.Client);
        loan.Draw(15_000, borrower, _clock.GetUtcNow());
        loan.Pay(5_000, borrower, _clock.GetUtcNow());
        loan.Draw(2_000, borrower, _clock.GetUtcNow());
        Assert.Equal(17_000m, (await _sut.CollectAsync(CancellationToken.None)).Money.DisbursedVolume);
        var radarRate = Assert.Single(m.Money.Rates, r => r.Source == ApplicationSource.Radar);
        Assert.Equal((1, offer.Rate), (radarRate.Approved, radarRate.AverageRate!.Value));
        Assert.Null(Assert.Single(m.Money.Rates, r => r.Source == ApplicationSource.Manual).AverageRate);
        // Загрузка лимита: у кофейни прогноз уходит в минус — часть дней лимит используется
        Assert.Equal((1, offer.Amount), (m.Money.Overdraft.Limits, m.Money.Overdraft.LimitVolume));
        Assert.InRange(m.Money.Overdraft.DaysInMinusShare!.Value, 0.01, 1);
        Assert.InRange(m.Money.Overdraft.AverageUsage!.Value, 0.001, 1);
    }

    [Fact]
    public async Task Control_group_compares_overdraft_take_up_with_shown_radar()
    {
        Event("coffee", "radar", FeedEventKind.Impression);
        Event("logistics", "radar", FeedEventKind.Holdout);
        Event("construction", "radar", FeedEventKind.Holdout);
        Event("construction", "radar", FeedEventKind.Holdout); // повторная загрузка ленты — та же компания
        _clock.Now += TimeSpan.FromMinutes(1);
        await TakeAsync("coffee", ProductCode.Overdraft, 450_000, 12, ApplicationSource.Radar, accept: true);
        // Холдаут тоже может взять овердрафт сам, через каталог — это и есть база сравнения
        var logistics = await TakeAsync("logistics", ProductCode.Overdraft, 300_000, 12, ApplicationSource.Manual, accept: true);
        Assert.Equal(ApplicationStatus.OfferAccepted, logistics.Status);

        var c = (await _sut.CollectAsync(CancellationToken.None)).ControlGroup;

        Assert.Equal(RadarControlGroup.DefaultPercent, c.HoldoutPercent);
        Assert.Equal((1, 1, 1.0), (c.ShownCompanies, c.ShownTook, c.ShownRate!.Value));
        Assert.Equal((2, 1, 0.5), (c.HoldoutCompanies, c.HoldoutTook, c.HoldoutRate!.Value));
        Assert.Equal(0.5, c.Uplift!.Value, 4);
    }

    [Fact]
    public async Task Application_without_progress_in_pipeline_needs_attention()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12, ApplicationSource.Radar);
        Assert.Equal(0, (await _sut.CollectAsync(CancellationToken.None)).Attention.Stuck);

        _clock.Now += PilotMetricsService.StuckAfter + TimeSpan.FromMinutes(1);
        var attention = (await _sut.CollectAsync(CancellationToken.None)).Attention;

        Assert.Equal(1, attention.Stuck);
        var item = Assert.Single(attention.Items);
        Assert.Equal((app.Id, ApplicationStatus.Submitted), (item.Id, item.Status));
        Assert.Equal("Конвейер не двигает заявку", item.Why);
    }

    [Fact]
    public async Task Stalled_application_needs_attention_at_once_with_reason()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12, ApplicationSource.Radar);
        // Конвейер исчерпал повторы шага (dead letter) — не ждём 5 минут, заявка сразу в «Требуют внимания»
        app.MarkStalled("БКИ не отвечает", _clock.Now);

        var attention = (await _sut.CollectAsync(CancellationToken.None)).Attention;

        Assert.Equal(1, attention.Stuck);
        Assert.Equal("Конвейер остановлен: БКИ не отвечает", Assert.Single(attention.Items).Why);
    }

    [Fact]
    public async Task Start_to_sent_counts_started_applications_that_were_submitted_the_same_day()
    {
        // Радар: форму открыли дважды за день — одно начало; заявку отправили
        Event("coffee", "start-radar", FeedEventKind.Start);
        Event("coffee", "start-radar", FeedEventKind.Start);
        await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12, ApplicationSource.Radar);
        // Каталог: розница начала и отправила, завод начал и бросил
        Event("retail", "start-manual", FeedEventKind.Start);
        await SubmitAsync("retail", ProductCode.Express, 1_000_000, 24, ApplicationSource.Manual);
        Event("factory", "start-manual", FeedEventKind.Start);
        // Калькулятор: заявка без события START (API, демо-данные) — в доходимость не входит
        await SubmitAsync("logistics", ProductCode.Express, 1_000_000, 24, ApplicationSource.Simulator);

        var m = await _sut.CollectAsync(CancellationToken.None);

        var radar = Assert.Single(m.Funnels, f => f.Source == ApplicationSource.Radar);
        Assert.Equal((1, 1, 1.0), (radar.Started, radar.Sent, radar.StartToSent!.Value));
        var catalog = Assert.Single(m.Funnels, f => f.Source == ApplicationSource.Manual);
        Assert.Equal((2, 1, 0.5), (catalog.Started, catalog.Sent, catalog.StartToSent!.Value));
        var calculator = Assert.Single(m.Funnels, f => f.Source == ApplicationSource.Simulator);
        Assert.Equal((0, 0, 1), (calculator.Started, calculator.Sent, calculator.Applications));
        Assert.Null(calculator.StartToSent);
        // Начало заявки — не карточка ленты
        Assert.Empty(m.Feed.Cards);
    }

    [Fact]
    public async Task Empty_pilot_has_no_rates_instead_of_zeroes()
    {
        var m = await _sut.CollectAsync(CancellationToken.None);
        Assert.Equal(0, m.Applications);
        Assert.Null(m.Decisions.AutoShare);
        Assert.Null(m.Decisions.ApprovalRate);
        Assert.Null(m.Decisions.Time.MedianSeconds);
        Assert.Null(m.Feed.ClickRate);
        Assert.Null(m.Decisions.ManualShareOfSubmitted);
        Assert.Equal((0m, 0m), (m.Money.ApprovedVolume, m.Money.DisbursedVolume));
        Assert.Null(m.Money.Overdraft.DaysInMinusShare);
        Assert.Null(m.ControlGroup.ShownRate);
        Assert.Null(m.ControlGroup.Uplift);
        Assert.Equal(4, m.Funnels.Count);
        Assert.Equal(ModelStabilityLevel.NoData, m.Model.Level);
    }

    [Fact]
    public async Task Model_stability_levels_follow_psi_thresholds()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12, ApplicationSource.Radar);
        await RunPipelineAsync(app.Id, TimeSpan.FromSeconds(2));
        var now = _clock.GetUtcNow();
        // Эталон «почти все баллы ≥ 0» совпадает с потоком, эталон «почти все баллы < 0» — нет
        var same = ScorecardModel.Embedded with { ScoreDistribution = new ScoreDistribution([0], [0.02, 0.98]) };
        var shifted = ScorecardModel.Embedded with { ScoreDistribution = new ScoreDistribution([0], [0.98, 0.02]) };
        IReadOnlyList<LoanApplication> enough = [.. Enumerable.Repeat(app, PilotMetricsService.MinPsiSample)];

        Assert.Equal(ModelStabilityLevel.Stable, PilotMetricsService.Stability(enough, now, same).Level);
        Assert.Equal(ModelStabilityLevel.Review, PilotMetricsService.Stability(enough, now, shifted).Level);
        Assert.Equal(ModelStabilityLevel.NoData, PilotMetricsService.Stability(enough, now.AddDays(PilotMetricsService.PsiWindowDays + 1), same).Level);
    }

    [Fact]
    public async Task Small_sample_has_no_traffic_light_even_with_shifted_scores()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12, ApplicationSource.Radar);
        await RunPipelineAsync(app.Id, TimeSpan.FromSeconds(2));
        var shifted = ScorecardModel.Embedded with { ScoreDistribution = new ScoreDistribution([0], [0.98, 0.02]) };
        IReadOnlyList<LoanApplication> few = [.. Enumerable.Repeat(app, PilotMetricsService.MinPsiSample - 1)];

        // Меньше 30 заявок — «мало данных» вместо красного «пересмотреть модель»; число остаётся ориентиром
        var stability = PilotMetricsService.Stability(few, _clock.GetUtcNow(), shifted);
        Assert.Equal(ModelStabilityLevel.InsufficientData, stability.Level);
        Assert.True(stability.SmallSample);
        Assert.NotNull(stability.Psi);
    }

    [Theory]
    [InlineData(new double[] { 10 }, 0.5, 10)]
    [InlineData(new double[] { 1, 2, 3, 4 }, 0.5, 2.5)]
    [InlineData(new double[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }, 0.9, 9.1)]
    public void Percentile_interpolates_like_postgres(double[] sorted, double p, double expected) =>
        Assert.Equal(expected, PilotMetricsService.Percentile(sorted, p));
}
