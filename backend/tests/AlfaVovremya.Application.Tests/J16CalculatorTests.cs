using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Feed;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlfaVovremya.Application.Tests;

/// <summary>
/// Пометка жюри J16: баги кабинета, овердрафт и калькулятор. Номер бага — в имени теста, числа «до» — в docs/jury/J16.md.
/// Баги 6, 7 и 8 — на стороне экрана: frontend/tests/calculator.test.ts.
/// </summary>
public class J16CalculatorTests
{
    private readonly FixedTimeProvider _clock = new();
    private readonly InMemoryApplicationRepository _repository = new();
    private readonly LoanApplicationService _service;
    private readonly PipelineProcessor _pipeline;
    private readonly CompanyInsightsService _insights;
    private readonly FeedService _feed;

    public J16CalculatorTests()
    {
        var gateway = new FakeBorrowerGateway(_clock);
        _service = new LoanApplicationService(_repository, gateway, new DocumentPolicy(), _clock, loans: _repository.Loans);
        _pipeline = new PipelineProcessor(_repository, gateway, new DecisionEngine(), _clock, NullLogger<PipelineProcessor>.Instance, _repository.Loans);
        _insights = new CompanyInsightsService(gateway, new CashflowForecaster(), new DecisionEngine(), _clock, _repository, new SoftCheckCache(_clock), loans: _repository.Loans);
        _feed = new FeedService(_insights, _repository, new InMemoryFeedRepository(), _clock);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Inn(string persona) => SeedPersonas.Get(persona).Inn;

    private static LoanRequest Overdraft(decimal amount) => new(ProductCode.Overdraft, amount, 12, false, false);

    private async Task<LoanApplication> SubmitAsync(string persona, ProductCode product, decimal amount, int term)
    {
        var app = await _service.SubmitAsync(Inn(persona),
            new SubmitApplicationCommand(product, amount, term, "Тест", false, false, new ConsentSet(true, true, true), ApplicationSource.Manual), "Клиент", null, Ct);
        await RunAsync(app);
        return app;
    }

    /// <summary>Как в демо: у ТехПрофиля инвестиционная заявка у аналитика, поэтому овердрафт тоже решает человек.</summary>
    private async Task<LoanApplication> FactoryOverdraftAsync()
    {
        var secured = await _service.SubmitAsync(Inn("factory"),
            new SubmitApplicationCommand(ProductCode.Secured, 55_000_000, 120, "Модернизация", true, false, new ConsentSet(true, true, true), ApplicationSource.Manual, SeedPersonas.FactoryPledge),
            "Клиент", null, Ct);
        await RunAsync(secured);
        var app = await SubmitAsync("factory", ProductCode.Overdraft, 5_000_000, 12);
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);
        return app;
    }

    private async Task RunAsync(LoanApplication app)
    {
        for (var i = 0; i < 10 && await _pipeline.AdvanceAsync(app.Id, Ct) is StepResult.Advanced; i++)
        {
        }
    }

    private async Task<LoanApplication> DisburseAsync(string persona, ProductCode product, decimal amount, int term)
    {
        var app = await SubmitAsync(persona, product, amount, term);
        Assert.Equal(ApplicationStatus.Approved, app.Status);
        await _service.AcceptOfferAsync(app.Id, "Клиент", Ct);
        await _service.SignAsync(app.Id, "Клиент", Ct);
        await RunAsync(app);
        Assert.Equal(ApplicationStatus.Disbursed, app.Status);
        return app;
    }

    // ---------- J16-R2: полный проход 5 компаний × 4 продукта × 4 суммы × залог × поручительство ----------

    [Theory]
    [MemberData(nameof(Grid))]
    public async Task J16_R2_calculator_equals_application_and_every_refusal_has_a_reason(string persona, ProductCode code)
    {
        var product = ProductCatalog.Get(code);
        var limit = (await _insights.SimulateAsync(Inn(persona), Request(code, product.MinAmount, false), Ct)).Limit;
        var amounts = new[] { product.MinAmount, Math.Clamp(limit, product.MinAmount, product.MaxAmount), Math.Min(Math.Max(limit, product.MinAmount) + 1_000_000, product.MaxAmount), product.MaxAmount };
        foreach (var amount in amounts.Distinct())
            foreach (var umbrella in new[] { false, true })
                foreach (var collateral in product.Collateral switch
                {
                    CollateralPolicy.None => new[] { false },
                    CollateralPolicy.Required => [true],
                    _ => [false, true],
                })
                {
                    var request = Request(code, amount, umbrella) with { Collateral = collateral, Pledge = collateral ? SeedPersonas.FactoryPledge : null };
                    var simulated = await _insights.SimulateAsync(Inn(persona), request, Ct);
                    var where = $"{persona} {code} {amount:N0} поручительство {umbrella} залог {collateral}";

                    if (simulated.Offer is { } offer)
                    {
                        Assert.True(offer.MonthlyPayment > 0, where);
                        Assert.True(offer.Amount <= amount && offer.Amount >= product.MinAmount, where);
                        Assert.True(offer.Amount < amount == simulated.LimitReason is not null || offer.TermMonths != request.TermMonths, where);
                        Assert.Equal(product.IsRevolving, offer.Revolving is not null);
                    }
                    else
                    {
                        Assert.Equal(Outcome.Rejected, simulated.Outcome);
                        Assert.True(simulated.StopFactors.Count > 0 || simulated.Advice.Count > 0, $"{where}: отказ без причины");
                    }
                    Assert.All(simulated.Alternatives ?? [], a => Assert.True(a.Offer.MonthlyPayment > 0 && a.Offer.Amount <= amount, where));

                    // Та же заявка через конвейер: исход, оферта и варианты — те же. Без выписки конвейер её попросит
                    var app = await _service.SubmitAsync(Inn(persona),
                        new SubmitApplicationCommand(code, amount, request.TermMonths, "Тест", collateral, umbrella, new ConsentSet(true, true, true), ApplicationSource.Manual, request.Pledge), "Клиент", null, Ct);
                    await RunAsync(app);
                    if (app.Status == ApplicationStatus.NeedInfo)
                        Assert.True(simulated.NeedsStatement, where);
                    else
                    {
                        Assert.Equal(simulated.Outcome, app.Decision!.Outcome);
                        Assert.Equal(simulated.Offer, app.Decision.Offer is { } o ? o with { ValidUntil = null } : null);
                        Assert.Equal(simulated.Alternatives ?? [], app.Decision.Alternatives ?? []);
                    }
                    if (app.Status is not (ApplicationStatus.Rejected or ApplicationStatus.Cancelled))
                        await _service.CancelAsync(app.Id, "Клиент", Ct);
                }
    }

    private static LoanRequest Request(ProductCode code, decimal amount, bool umbrella)
    {
        var product = ProductCatalog.Get(code);
        var collateral = product.Collateral == CollateralPolicy.Required;
        return new LoanRequest(code, amount, Math.Max(product.MinTerm, Math.Min(36, product.MaxTerm)), collateral, umbrella, collateral ? SeedPersonas.FactoryPledge : null);
    }

    // ---------- Баги 1 и 10: контроферта аналитика ----------

    [Fact]
    public async Task J16_1_counter_offer_preview_equals_the_offer_the_client_gets()
    {
        // ТехПрофиль, овердрафт, 500 тыс. под 25%: экран считал 10 417 ₽ без платы за лимит, в оферте 10 833,34 ₽
        var app = await FactoryOverdraftAsync();
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);
        var terms = new UnderwriterTerms(500_000, 12, 0.25m);

        var preview = await _service.PreviewCounterOfferAsync(app.Id, terms, Ct);

        Assert.Null(preview.Problem);
        Assert.Equal(10_833.34m, preview.Offer!.MonthlyPayment);
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);
        await _service.DecideAsync(app.Id, UnderwriterVerdict.CounterOffer, "Первый", null, Ct, terms, "analyst");
        if (app.PendingDecision is not null)
            await _service.DecideAsync(app.Id, UnderwriterVerdict.CounterOffer, "Второй", null, Ct, terms, "analyst2");
        Assert.Equal(ApplicationStatus.CounterOffer, app.Status);
        Assert.Equal(app.Decision!.Offer! with { ValidUntil = null }, preview.Offer);
    }

    [Fact]
    public async Task J16_10_preview_names_the_minimum_rate_and_refuses_below_it()
    {
        var app = await FactoryOverdraftAsync();

        var preview = await _service.PreviewCounterOfferAsync(app.Id, new UnderwriterTerms(500_000, 12, 0.24m), Ct);

        Assert.Equal(0.2475m, preview.MinRate);
        Assert.Contains("ниже цены риска", preview.Problem);
        // Та же причина, что у отправленного решения
        var refusal = await Assert.ThrowsAsync<DomainException>(() =>
            _service.DecideAsync(app.Id, UnderwriterVerdict.CounterOffer, "Аналитик", null, Ct, new UnderwriterTerms(500_000, 12, 0.24m)));
        Assert.Equal(refusal.Message, preview.Problem);
        Assert.Null((await _service.PreviewCounterOfferAsync(app.Id, new UnderwriterTerms(500_000, 12, preview.MinRate), Ct)).Problem);
    }

    [Theory]
    [InlineData(50_000, 12, "Сумма")]
    [InlineData(500_000, 24, "Срок")]
    [InlineData(1_900_000, 12, "выше лимита")]
    public async Task J16_10_preview_explains_terms_the_server_would_not_accept(decimal amount, int term, string reason)
    {
        var app = await FactoryOverdraftAsync();
        Assert.Contains(reason, (await _service.PreviewCounterOfferAsync(app.Id, new UnderwriterTerms(amount, term, null), Ct)).Problem);
    }

    // ---------- Баг 2: «разрыв закрыт» ----------

    [Fact]
    public async Task J16_2_overdraft_without_a_gap_does_not_claim_to_close_it()
    {
        await DisburseAsync("logistics", ProductCode.Overdraft, 600_000, 12);
        var insight = await _insights.GetCashflowAsync(Inn("logistics"), Ct);

        Assert.Null(insight.Forecast.Gap);
        Assert.Null(insight.Coverage);
    }

    [Theory]
    [InlineData(500_000, true)]
    [InlineData(100_000, false)]
    public async Task J16_2_overdraft_says_how_much_of_the_gap_it_closes(decimal limit, bool full)
    {
        await DisburseAsync("coffee", ProductCode.Overdraft, limit, 12);
        var insight = await _insights.GetCashflowAsync(Inn("coffee"), Ct);

        Assert.Equal(full, insight.Coverage!.Full);
        Assert.Equal(insight.Forecast.Gap!.Amount, insight.Coverage.Gap);
        Assert.Equal(full ? insight.Forecast.Gap.Amount : limit, insight.Coverage.Covered);
    }

    // ---------- Баг 5: единая подача стоимости ----------

    [Fact]
    // verifies: J16-R1
    public async Task J16_5_overdraft_cost_is_the_same_in_calculator_application_and_offer()
    {
        var simulated = (await _insights.SimulateAsync(Inn("coffee"), Overdraft(500_000), Ct)).Offer!;
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 500_000, 12);
        var offered = app.Decision!.Offer!;

        // 500 тыс. под 24%: 328,77 ₽ в день, 3 287,67 ₽ за 10 дней, 10 000 ₽ в месяц и 416,67 ₽ плата за лимит
        var expected = new RevolvingCost(328.77m, 3_287.67m, 10_000m, 416.67m, 10_416.67m);
        Assert.Equal(expected, simulated.Revolving);
        Assert.Equal(expected, offered.Revolving);
        Assert.Equal(offered.MonthlyPayment, offered.Revolving!.TotalPerMonth);
        var loan = (await _insights.SimulateAsync(Inn("coffee"), new LoanRequest(ProductCode.Express, 800_000, 24, false, false), Ct)).Offer!;
        Assert.Null(loan.Revolving);
    }

    // ---------- Баг 3: обещание без механизма ----------

    [Fact]
    public async Task J16_3_feed_does_not_promise_early_warning_until_monitoring_exists()
    {
        var app = await DisburseAsync("coffee", ProductCode.Express, 800_000, 24);

        var card = (await _feed.BuildAsync(Inn("coffee"), Ct)).Items.Single(i => i.Id == $"status-{app.Id}");

        // Механизм предупреждений — J3-R13. Появится он — вернётся и текст, вместе с проверкой, что сигнал приходит
        Assert.DoesNotContain("предупредим", card.Body);
        Assert.DoesNotContain("сдвинуть", card.Body);
    }

    // ---------- Баг 4: вариант, равный оферте ----------

    [Fact]
    public async Task J16_4_coffee_600k_overdraft_shows_no_alternative_equal_to_the_offer()
    {
        var decision = await _insights.SimulateAsync(Inn("coffee"), Overdraft(600_000), Ct);

        Assert.Equal(Outcome.CounterOffer, decision.Outcome);
        Assert.Equal(500_000m, decision.Offer!.Amount);
        Assert.Empty(decision.Alternatives!);
        // Нет вариантов — нет и обещания, что они ниже
        Assert.DoesNotContain(decision.Advice, a => a.Contains("варианты"));
    }

    public static TheoryData<string, ProductCode> Grid()
    {
        var data = new TheoryData<string, ProductCode>();
        foreach (var p in SeedPersonas.All)
            foreach (var product in ProductCatalog.All)
                data.Add(p.Id, product.Code);
        return data;
    }

    [Theory]
    [MemberData(nameof(Grid))]
    public async Task J16_4_no_alternative_repeats_the_offer(string persona, ProductCode code)
    {
        var product = ProductCatalog.Get(code);
        foreach (var amount in new[] { product.MinAmount, product.MaxAmount / 10, product.MaxAmount }.Select(a => Math.Max(a, product.MinAmount)))
        {
            var collateral = product.Collateral == CollateralPolicy.Required;
            var request = new LoanRequest(code, amount, product.MaxTerm, collateral, false, collateral ? SeedPersonas.FactoryPledge : null);
            var decision = await _insights.SimulateAsync(Inn(persona), request, Ct);

            Assert.DoesNotContain(decision.Alternatives ?? [], a => a.Offer == decision.Offer && a.Umbrella == request.Umbrella);
        }
    }

    // ---------- Баг 9: прогноз после подключения овердрафта ----------

    [Fact]
    // verifies: J3-R17
    public async Task J16_9_forecast_after_overdraft_includes_the_limit_fee()
    {
        var before = (await _insights.GetCashflowAsync(Inn("logistics"), Ct)).Forecast;
        // 600 тыс. под 1% в год — 6 000 ₽, 500 ₽ в месяц. Выдан 20 октября, прогноз до 19 декабря: одно списание, 20 ноября
        await DisburseAsync("logistics", ProductCode.Overdraft, 600_000, 12);
        var after = (await _insights.GetCashflowAsync(Inn("logistics"), Ct)).Forecast;

        Assert.Equal(before.Forecast[0].Balance, after.Forecast[0].Balance);
        Assert.Equal(before.Forecast[^1].Balance - 500m, after.Forecast[^1].Balance);
        Assert.Equal(new DateOnly(2026, 11, 20), after.Forecast.Single(p => p.Outflows.Any(o => o.Name.StartsWith("Плата за лимит") && o.Amount == 500m)).Date);
    }

    [Fact]
    // verifies: J3-R17
    public async Task J16_9_forecast_charges_interest_for_days_below_zero()
    {
        // Кофейня: разрыв есть, лимит его закрывает — за дни в минусе банк берёт проценты, к концу горизонта остаток меньше
        var before = (await _insights.GetCashflowAsync(Inn("coffee"), Ct)).Forecast;
        var app = await DisburseAsync("coffee", ProductCode.Overdraft, 500_000, 12);
        var after = (await _insights.GetCashflowAsync(Inn("coffee"), Ct)).Forecast;

        var fee = app.Decision!.Offer!.LimitFeePerMonth;
        var interest = before.Forecast.Sum(p => Math.Max(0, -p.Balance)) * app.Decision.Offer.Rate / 365;
        Assert.True(interest > 0, "у кофейни пропал разрыв — сюжет теста сломан");
        Assert.Equal((double)(before.Forecast[^1].Balance - fee - interest), (double)after.Forecast[^1].Balance, 50d);
        Assert.True(after.Forecast[^1].Balance < before.Forecast[^1].Balance - fee);
    }

    // ---------- Баг 11: настоящая причина контроферты ----------

    [Theory]
    [InlineData("logistics", ProductCode.Growth, 25_000_000, 36, LimitedBy.Cashflow)]
    [InlineData("logistics", ProductCode.Overdraft, 5_000_000, 12, LimitedBy.Turnover)]
    [InlineData("coffee", ProductCode.Overdraft, 20_000_000, 12, LimitedBy.Turnover)]
    public async Task J16_11_limit_reason_is_the_ceiling_that_equals_the_limit(string persona, ProductCode product, decimal amount, int term, LimitedBy expected)
    {
        var decision = await _insights.SimulateAsync(Inn(persona), new LoanRequest(product, amount, term, false, false), Ct);
        Assert.Equal(expected, decision.LimitReason!.Code);
        if (expected == LimitedBy.Cashflow) Assert.Equal(decision.MaxAmountByDscr, decision.Limit);
        else Assert.True(decision.MaxAmountByDscr > decision.Limit);
    }

    [Fact]
    public async Task J16_11_counter_offer_names_the_turnover_limit_not_the_cash_flow()
    {
        var decision = await _insights.SimulateAsync(Inn("coffee"), Overdraft(600_000), Ct);

        Assert.True(decision.Dscr > 3, "поток с большим запасом, причина не в нём");
        Assert.Equal(LimitedBy.Turnover, decision.LimitReason!.Code);
        Assert.Contains("30% месячного оборота", decision.LimitReason.Text);
        Assert.Contains("30% месячного оборота", decision.Advice[0]);
    }
}
