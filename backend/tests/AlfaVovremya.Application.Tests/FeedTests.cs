using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Feed;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlfaVovremya.Application.Tests;

public class FeedTests
{
    private readonly FixedTimeProvider _clock = new();
    private readonly InMemoryApplicationRepository _applications = new();
    private readonly InMemoryFeedRepository _feed = new();
    private readonly LoanApplicationService _service;
    private readonly PipelineProcessor _pipeline;
    private readonly FakeBorrowerGateway _gateway;
    private readonly CompanyInsightsService _insights;
    private readonly FeedService _sut;

    public FeedTests()
    {
        var gateway = _gateway = new FakeBorrowerGateway(_clock);
        var insights = _insights = new CompanyInsightsService(gateway, new CashflowForecaster(), new DecisionEngine(), _clock, _applications, new SoftCheckCache(_clock), loans: _applications.Loans);
        _service = new LoanApplicationService(_applications, gateway, new DocumentPolicy(), _clock, loans: _applications.Loans);
        _pipeline = new PipelineProcessor(_applications, gateway, new DecisionEngine(), _clock, NullLogger<PipelineProcessor>.Instance, _applications.Loans);
        _sut = new FeedService(insights, _applications, _feed, _clock);
    }

    private static string Inn(string persona) => SeedPersonas.Get(persona).Inn;

    private async Task<LoanApplication> SubmitAndDecideAsync(string persona, ProductCode product, decimal amount, int term, ApplicationSource source = ApplicationSource.Manual)
    {
        var app = await _service.SubmitAsync(Inn(persona),
            new SubmitApplicationCommand(product, amount, term, "Тест", false, false, new ConsentSet(true, true, true), source), "Клиент", null, CancellationToken.None);
        for (var i = 0; i < 10 && await _pipeline.AdvanceAsync(app.Id, CancellationToken.None) is StepResult.Advanced; i++)
        {
        }
        return app;
    }

    /// <summary>Лента говорит то же, что карточка заявки: что просит аналитик, а не шаблон про выписку.</summary>
    [Fact]
    public async Task Status_card_repeats_what_analyst_asked_for()
    {
        var app = await _service.SubmitAsync(Inn("factory"),
            new SubmitApplicationCommand(ProductCode.Secured, 55_000_000, 120, "Модернизация", true, false, new ConsentSet(true, true, true), ApplicationSource.Manual, SeedPersonas.FactoryPledge),
            "Клиент", null, CancellationToken.None);
        for (var i = 0; i < 10 && await _pipeline.AdvanceAsync(app.Id, CancellationToken.None) is StepResult.Advanced; i++)
        {
        }
        await _service.DecideAsync(app.Id, UnderwriterVerdict.RequestInfo, "Андеррайтер", "Отчёт об оценке залога", CancellationToken.None);

        var card = (await _sut.BuildAsync(Inn("factory"), CancellationToken.None)).Items.Single(i => i.Id == $"status-{app.Id}");

        Assert.Equal("Аналитик просит документы", card.Title);
        Assert.Contains("Отчёт об оценке залога", card.Body);
        Assert.DoesNotContain("выписк", card.Body);
    }

    [Fact]
    public async Task Status_card_of_secured_loan_at_analyst_names_the_product_review_time()
    {
        var app = await _service.SubmitAsync(Inn("factory"),
            new SubmitApplicationCommand(ProductCode.Secured, 55_000_000, 120, "Модернизация", true, false, new ConsentSet(true, true, true), ApplicationSource.Manual, SeedPersonas.FactoryPledge),
            "Клиент", null, CancellationToken.None);
        for (var i = 0; i < 10 && await _pipeline.AdvanceAsync(app.Id, CancellationToken.None) is StepResult.Advanced; i++)
        {
        }

        var card = (await _sut.BuildAsync(Inn("factory"), CancellationToken.None)).Items.Single(i => i.Id == $"status-{app.Id}");

        Assert.Equal(ApplicationStatus.ManualReview, app.Status);
        Assert.Contains("3–5 рабочих дней", card.Body);
    }

    [Fact]
    public async Task Feed_survives_bureau_outage_without_radar_card()
    {
        _gateway.BureauDown = true;

        var view = await _sut.BuildAsync(Inn("coffee"), CancellationToken.None);

        // Радар пропадает с пометкой, материалы и прогноз остаются
        Assert.DoesNotContain(view.Items, i => i.Id == FeedService.RadarCardId);
        Assert.NotEmpty(view.Items);
        Assert.Contains("бюро", view.Notice);
        var cashflow = await _insights.GetCashflowAsync(Inn("coffee"), CancellationToken.None);
        Assert.NotNull(cashflow.Forecast.Gap);
        Assert.Null(cashflow.Offer);
        Assert.Equal(CompanyInsightsService.RadarUnavailableNotice, cashflow.RadarNotice);
    }

    [Fact]
    public async Task Soft_check_for_radar_is_cached_for_five_minutes()
    {
        await _insights.GetCashflowAsync(Inn("coffee"), CancellationToken.None);
        await _insights.GetCashflowAsync(Inn("coffee"), CancellationToken.None);
        Assert.Equal(1, _gateway.Calls(EnrichmentSources.Bureau));

        // Внутри 5 минут сбой бюро не мешает радару: оценка из кэша
        _gateway.BureauDown = true;
        _clock.Now = _clock.Now.AddMinutes(4);
        Assert.NotNull((await _insights.GetCashflowAsync(Inn("coffee"), CancellationToken.None)).Offer);

        _gateway.BureauDown = false;
        _clock.Now = _clock.Now.AddMinutes(2);
        Assert.NotNull((await _insights.GetCashflowAsync(Inn("coffee"), CancellationToken.None)).Offer);
        Assert.Equal(2, _gateway.Calls(EnrichmentSources.Bureau));
    }

    [Fact]
    public void Control_group_is_ten_percent_by_inn_hash_and_keeps_demo_companies()
    {
        var control = new RadarControlGroup();
        Assert.All(SeedPersonas.All, p => Assert.False(control.IsHoldout(p.Inn), $"{p.Id} не должна попасть в контрольную группу"));
        var random = new Random(7);
        var inns = Enumerable.Range(0, 20_000).Select(_ => random.NextInt64(1_000_000_000, 9_999_999_999).ToString()).ToList();
        var share = inns.Count(control.IsHoldout) / (double)inns.Count;
        Assert.InRange(share, 0.09, 0.11);
        // Детерминированно: тот же ИНН — та же группа
        Assert.Equal(inns.Select(control.IsHoldout), inns.Select(new RadarControlGroup().IsHoldout));
    }

    [Fact]
    public async Task Holdout_company_sees_no_radar_and_exposure_is_logged()
    {
        var holdout = new FeedService(_insights, _applications, _feed, _clock, new RadarControlGroup(100));

        var view = await holdout.BuildAsync(Inn("coffee"), CancellationToken.None);

        Assert.DoesNotContain(view.Items, i => i.Id == FeedService.RadarCardId);
        Assert.Null(view.Notice);
        var exposure = Assert.Single(_feed.Events);
        Assert.Equal((Inn("coffee"), FeedService.RadarCardId, FeedEventKind.Holdout), (exposure.CompanyInn, exposure.CardId, exposure.Kind));
        // Клиент не может записать себя в контрольную группу
        await Assert.ThrowsAsync<DomainException>(() => _sut.RecordAsync(Inn("coffee"), [new FeedEventInput("radar", FeedEventKind.Holdout, null)], CancellationToken.None));
    }

    [Fact]
    public void Seed_cards_are_data_with_unique_ids()
    {
        var cards = FeedSeed.Load();
        Assert.True(cards.Count >= 10);
        Assert.Equal(cards.Count, cards.Select(c => c.Id).Distinct().Count());
        Assert.All(cards, c => Assert.True(c.Enabled && c.Priority is >= 0 and <= FeedCard.MaxPriority));
        Assert.Contains(cards, c => c.Audience.Months is { Count: > 0 });
        Assert.Contains(cards, c => c.Boosts.Any(b => b.Signal == FeedSignal.LimitedApplication));
    }

    [Fact]
    public async Task Coffee_feed_puts_radar_first_and_explains_every_card()
    {
        var view = await _sut.BuildAsync(Inn("coffee"), CancellationToken.None);

        var radar = view.Items[0];
        Assert.Equal(FeedService.RadarCardId, radar.Id);
        Assert.Equal(FeedKind.Radar, radar.Kind);
        Assert.Contains("source=radar", radar.Action!.To);
        Assert.Contains("card=radar", radar.Action.To);
        Assert.All(view.Items, i => Assert.NotEmpty(i.Why));
        Assert.Equal(view.Items.OrderByDescending(i => i.Weight).Select(i => i.Weight), view.Items.Select(i => i.Weight));

        // Отрасль и сезон: «кофейни в ноябре» видит общепит в октябре, а новости логистики — нет
        var winter = Assert.Single(view.Items, i => i.Id == "n-horeca-winter");
        Assert.Contains("Актуально в этом месяце", winter.Why);
        Assert.DoesNotContain(view.Items, i => i.Id == "n-logistics-fuel");
        Assert.Contains("общепит", view.Signals);
        Assert.Contains("заявок нет", view.Signals);
    }

    [Fact]
    public async Task Bank_disables_card_and_changes_priority()
    {
        await _sut.ConfigureCardAsync("n-horeca-winter", enabled: false, priority: 10, "Маркетолог (marketing)", CancellationToken.None);
        var umbrella = await _sut.ConfigureCardAsync("p-umbrella", enabled: true, priority: 90, "Маркетолог (marketing)", CancellationToken.None);

        var view = await _sut.BuildAsync(Inn("coffee"), CancellationToken.None);

        Assert.DoesNotContain(view.Items, i => i.Id == "n-horeca-winter");
        Assert.Equal("p-umbrella", view.Items[1].Id); // сразу после радара: 90 > статусов и прочих материалов
        Assert.Equal("Маркетолог (marketing)", umbrella.UpdatedBy);
        Assert.Equal(_clock.GetUtcNow(), umbrella.UpdatedAt);
        await Assert.ThrowsAsync<DomainException>(() => _sut.ConfigureCardAsync("p-umbrella", true, 101, "x", CancellationToken.None));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.ConfigureCardAsync("no-such-card", true, 10, "x", CancellationToken.None));
    }

    [Fact]
    public async Task Card_outside_its_dates_is_hidden()
    {
        _clock.Now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.FromHours(3));
        var view = await _sut.BuildAsync(Inn("coffee"), CancellationToken.None);
        Assert.DoesNotContain(view.Items, i => i.Id == "n-regional-kazan"); // заявки до 15 декабря
    }

    [Fact]
    public async Task Dismissed_card_is_hidden_only_for_that_company()
    {
        await _sut.RecordAsync(Inn("coffee"), [new FeedEventInput("n-key-rate", FeedEventKind.Dismiss, null)], CancellationToken.None);

        Assert.DoesNotContain((await _sut.BuildAsync(Inn("coffee"), CancellationToken.None)).Items, i => i.Id == "n-key-rate");
        Assert.Contains((await _sut.BuildAsync(Inn("logistics"), CancellationToken.None)).Items, i => i.Id == "n-key-rate");
    }

    [Fact]
    // verifies: J16-R4
    public async Task Open_overdraft_application_replaces_radar_with_status_card()
    {
        var app = await SubmitAndDecideAsync("coffee", ProductCode.Overdraft, 450_000, 12, ApplicationSource.Radar);
        Assert.Equal(ApplicationStatus.Approved, app.Status);

        var view = await _sut.BuildAsync(Inn("coffee"), CancellationToken.None);

        Assert.DoesNotContain(view.Items, i => i.Kind == FeedKind.Radar);
        var status = Assert.Single(view.Items, i => i.Id == $"status-{app.Id}");
        Assert.Contains("одобрено", status.Title);
        Assert.Contains("заявок: 1", view.Signals);
    }

    [Fact]
    public async Task Limited_application_raises_umbrella_program()
    {
        var before = Assert.Single((await _sut.BuildAsync(Inn("logistics"), CancellationToken.None)).Items, i => i.Id == "p-umbrella");
        var app = await SubmitAndDecideAsync("logistics", ProductCode.Growth, 25_000_000, 36);
        Assert.Contains(app.Status, new[] { ApplicationStatus.CounterOffer, ApplicationStatus.ManualReview, ApplicationStatus.Rejected });

        var after = Assert.Single((await _sut.BuildAsync(Inn("logistics"), CancellationToken.None)).Items, i => i.Id == "p-umbrella");

        Assert.Equal(before.Weight + 45, after.Weight);
        Assert.Contains("поручительство может помочь", after.Why.Last());
    }

    /// <summary>Карточка поручительства поднимается, только если оно правда помогло бы заявке, а не всем, кто у аналитика.</summary>
    [Theory]
    [InlineData("coffee", ProductCode.Overdraft, 3_000_000, 12)] // потолок — оборот, надбавки за риск нет: поручительство ничего не меняет
    [InlineData("factory", ProductCode.Secured, 55_000_000, 120)] // залоговый кредит всегда у аналитика, поручительство к нему не применяется
    public async Task Umbrella_program_is_not_raised_when_guarantee_would_not_help(string persona, ProductCode product, int amount, int term)
    {
        var before = Assert.Single((await _sut.BuildAsync(Inn(persona), CancellationToken.None)).Items, i => i.Id == "p-umbrella");
        var secured = product == ProductCode.Secured;
        var app = await _service.SubmitAsync(Inn(persona),
            new SubmitApplicationCommand(product, amount, term, "Тест", secured, false, new ConsentSet(true, true, true), ApplicationSource.Manual, secured ? SeedPersonas.FactoryPledge : null),
            "Клиент", null, CancellationToken.None);
        for (var i = 0; i < 10 && await _pipeline.AdvanceAsync(app.Id, CancellationToken.None) is StepResult.Advanced; i++)
        {
        }
        Assert.Contains(app.Status, new[] { ApplicationStatus.CounterOffer, ApplicationStatus.ManualReview });

        var after = Assert.Single((await _sut.BuildAsync(Inn(persona), CancellationToken.None)).Items, i => i.Id == "p-umbrella");

        Assert.Equal(before.Weight, after.Weight);
        Assert.DoesNotContain(after.Why, w => w.Contains("поручительство", StringComparison.Ordinal));
    }

    /// <summary>Отраслевые материалы — своей отрасли: маркировка молочной продукции не нужна магазину садового инвентаря, тягачи — заводу.</summary>
    [Fact]
    public async Task Industry_cards_reach_only_their_industry()
    {
        async Task<IReadOnlyList<string>> Ids(string persona) => [.. (await _sut.BuildAsync(Inn(persona), CancellationToken.None)).Items.Select(i => i.Id)];

        Assert.Contains("n-horeca-menu", await Ids("coffee"));
        Assert.DoesNotContain("n-horeca-menu", await Ids("retail"));
        Assert.Contains("n-logistics-leasing", await Ids("logistics"));
        Assert.DoesNotContain("n-logistics-leasing", await Ids("factory"));
    }

    /// <summary>График платежей появляется в кабинете после выдачи кредита; до выдачи лента его не обещает, у овердрафта графика нет.</summary>
    [Fact]
    public async Task Status_cards_promise_payment_schedule_only_for_disbursed_loan()
    {
        var approved = await SubmitAndDecideAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        var counter = await SubmitAndDecideAsync("logistics", ProductCode.Growth, 25_000_000, 36);
        Assert.Equal(ApplicationStatus.Approved, approved.Status);
        Assert.Equal(ApplicationStatus.CounterOffer, counter.Status);

        foreach (var (persona, app) in new[] { ("coffee", approved), ("logistics", counter) })
        {
            var card = (await _sut.BuildAsync(Inn(persona), CancellationToken.None)).Items.Single(i => i.Id == $"status-{app.Id}");
            Assert.DoesNotContain("график", card.Body, StringComparison.OrdinalIgnoreCase);
        }

        await _service.AcceptOfferAsync(approved.Id, "Клиент", CancellationToken.None);
        await _service.SignAsync(approved.Id, "Клиент", CancellationToken.None);
        for (var i = 0; i < 5 && await _pipeline.AdvanceAsync(approved.Id, CancellationToken.None) is StepResult.Advanced; i++)
        {
        }
        Assert.Equal(ApplicationStatus.Disbursed, approved.Status);
        var overdraft = (await _sut.BuildAsync(Inn("coffee"), CancellationToken.None)).Items.Single(i => i.Id == $"status-{approved.Id}");
        Assert.DoesNotContain("график", overdraft.Body + overdraft.Action?.Label, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Start_event_accepts_only_application_channel()
    {
        await _sut.RecordAsync(Inn("coffee"), [new FeedEventInput("start-manual", FeedEventKind.Start, null)], CancellationToken.None);
        Assert.Equal("start-manual", Assert.Single(_feed.Events, e => e.Kind == FeedEventKind.Start).CardId);
        await Assert.ThrowsAsync<DomainException>(() => _sut.RecordAsync(Inn("coffee"), [new FeedEventInput("radar", FeedEventKind.Start, null)], CancellationToken.None));
    }

    [Fact]
    public async Task Apply_event_links_card_to_application_of_same_company()
    {
        var app = await SubmitAndDecideAsync("coffee", ProductCode.Overdraft, 450_000, 12, ApplicationSource.Radar);

        await _sut.RecordAsync(Inn("coffee"),
            [new FeedEventInput("radar", FeedEventKind.Click, null), new FeedEventInput("radar", FeedEventKind.Apply, app.Id)], CancellationToken.None);

        Assert.Equal(app.Id, Assert.Single(_feed.Events, e => e.Kind == FeedEventKind.Apply).ApplicationId);
        Assert.Null(Assert.Single(_feed.Events, e => e.Kind == FeedEventKind.Click).ApplicationId);
        // Чужая заявка, событие без заявки, мусорный код карточки и слишком большой пакет — отказ
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.RecordAsync(Inn("logistics"), [new FeedEventInput("radar", FeedEventKind.Apply, app.Id)], CancellationToken.None));
        await Assert.ThrowsAsync<DomainException>(() => _sut.RecordAsync(Inn("coffee"), [new FeedEventInput("radar", FeedEventKind.Apply, null)], CancellationToken.None));
        await Assert.ThrowsAsync<DomainException>(() => _sut.RecordAsync(Inn("coffee"), [new FeedEventInput("<script>", FeedEventKind.Click, null)], CancellationToken.None));
        await Assert.ThrowsAsync<DomainException>(() => _sut.RecordAsync(Inn("coffee"),
            Enumerable.Repeat(new FeedEventInput("radar", FeedEventKind.Impression, null), FeedService.MaxEventsPerRequest + 1).ToList(), CancellationToken.None));
    }

    [Fact]
    public void Audience_rules_filter_by_form_and_age()
    {
        var card = new FeedCard("young-ip", FeedKind.Insight, "t", "b", null, 10, new FeedAudience(Forms: ["ИП"], MaxAgeMonths: 12), null, null, null, null);
        var ip = SeedPersonas.Get("coffee").Registration;
        var llc = SeedPersonas.Get("logistics").Registration;
        var today = new DateOnly(2026, 10, 20);

        Assert.Equal(40, FeedService.Match(card, ip, 6, today, false)!.Weight); // 10 + бонус за возраст
        Assert.Null(FeedService.Match(card, ip, 30, today, false));
        Assert.Null(FeedService.Match(card, llc, 6, today, false));
        Assert.Equal(Industry.Horeca, ip.Industry);
    }

    [Theory]
    [InlineData(353_400, "353 тыс. ₽")]
    [InlineData(1_250_000, "1,25 млн ₽")]
    [InlineData(25_000_000, "25 млн ₽")]
    [InlineData(-730_000, "−730 тыс. ₽")]
    public void Amounts_are_formatted_like_frontend(decimal value, string expected) =>
        Assert.Equal(expected, FeedService.RubShort(value));

    [Fact]
    public void Dates_use_russian_genitive() =>
        Assert.Equal("3 ноября", FeedService.DayMonth(new DateOnly(2026, 11, 3)));
}
