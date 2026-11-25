using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlfaVovremya.Application.Tests;

/// <summary>Банк учитывает собственные обязательства клиента: лимиты не складываются, дубли заявок не создаются.</summary>
public class OwnExposureTests
{
    private readonly FixedTimeProvider _clock = new();
    private readonly InMemoryApplicationRepository _repository = new();
    private readonly FakeBorrowerGateway _gateway;
    private readonly LoanApplicationService _service;
    private readonly PipelineProcessor _pipeline;

    public OwnExposureTests()
    {
        _gateway = new FakeBorrowerGateway(_clock);
        _service = new LoanApplicationService(_repository, _gateway, new DocumentPolicy(), _clock, loans: _repository.Loans);
        _pipeline = new PipelineProcessor(_repository, _gateway, new DecisionEngine(), _clock, NullLogger<PipelineProcessor>.Instance, _repository.Loans);
    }

    private Task<LoanApplication> SubmitAsync(string persona, ProductCode product, decimal amount, int term, string? key = null) =>
        _service.SubmitAsync(
            SeedPersonas.Get(persona).Inn,
            new SubmitApplicationCommand(product, amount, term, "Тест", product == ProductCode.Secured, false, new ConsentSet(true, true, true), ApplicationSource.Manual,
                product == ProductCode.Secured ? SeedPersonas.FactoryPledge : null),
            "Клиент", key, CancellationToken.None);

    private async Task RunPipelineAsync(Guid id)
    {
        for (var i = 0; i < 10; i++)
            if (await _pipeline.AdvanceAsync(id, CancellationToken.None) is not StepResult.Advanced) return;
    }

    private async Task<LoanApplication> DisburseAsync(string persona, ProductCode product, decimal amount, int term)
    {
        var app = await SubmitAsync(persona, product, amount, term);
        await RunPipelineAsync(app.Id);
        Assert.Equal(ApplicationStatus.Approved, app.Status);
        await _service.AcceptOfferAsync(app.Id, "Клиент", CancellationToken.None);
        await _service.SignAsync(app.Id, "Клиент", CancellationToken.None);
        await RunPipelineAsync(app.Id);
        Assert.Equal(ApplicationStatus.Disbursed, app.Status);
        return app;
    }

    private IReadOnlyList<Loan> Loans(string inn) => _repository.Loans.ListByCompanyAsync(inn, CancellationToken.None).Result;

    [Fact]
    public async Task Second_application_for_the_same_product_is_refused_while_first_is_open()
    {
        var first = await SubmitAsync("coffee", ProductCode.Express, 800_000, 24);
        var error = await Assert.ThrowsAsync<DomainException>(() => SubmitAsync("coffee", ProductCode.Express, 500_000, 12));
        Assert.Contains($"A-{first.Number}", error.Message);
    }

    [Fact]
    public async Task Second_overdraft_is_refused_after_the_first_is_disbursed()
    {
        await DisburseAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        var error = await Assert.ThrowsAsync<DomainException>(() => SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12));
        Assert.Contains("овердрафт", error.Message);
    }

    [Fact]
    public async Task Disbursed_loan_is_counted_in_debt_service_of_the_next_decision()
    {
        var insights = new CompanyInsightsService(_gateway, new CashflowForecaster(), new DecisionEngine(), _clock, _repository, loans: _repository.Loans);
        var inn = SeedPersonas.Get("coffee").Inn;
        var request = new LoanRequest(ProductCode.Growth, 1_500_000, 24, false, false);
        var before = await insights.SimulateAsync(inn, request, CancellationToken.None);

        await DisburseAsync("coffee", ProductCode.Express, 800_000, 24);
        var after = await insights.SimulateAsync(inn, request, CancellationToken.None);

        Assert.True(after.Dscr < before.Dscr, $"DSCR должен упасть после выдачи: было {before.Dscr}, стало {after.Dscr}");
        Assert.True(after.MaxAmountByDscr < before.MaxAmountByDscr);
    }

    [Fact]
    public async Task Expired_offer_neither_blocks_new_application_nor_counts_as_debt()
    {
        var first = await SubmitAsync("coffee", ProductCode.Express, 800_000, 24);
        await RunPipelineAsync(first.Id);
        Assert.Equal(ApplicationStatus.Approved, first.Status);
        var inn = SeedPersonas.Get("coffee").Inn;

        _clock.Now = _clock.Now.AddDays(LoanApplication.OfferValidDays + 1);
        Assert.Empty(await OwnExposures.LoadAsync(_repository, inn, null, _clock.GetUtcNow(), CancellationToken.None));

        // Новая заявка закрывает просроченную оферту, а не получает «уже есть заявка»
        var second = await SubmitAsync("coffee", ProductCode.Express, 800_000, 24);
        Assert.Equal(ApplicationStatus.Cancelled, first.Status);
        Assert.Contains("Срок предложения истёк", first.History[^1].Note);
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public async Task Disbursed_loan_shows_up_in_balance_and_forecast_payments()
    {
        var insights = new CompanyInsightsService(_gateway, new CashflowForecaster(), new DecisionEngine(), _clock, _repository, loans: _repository.Loans);
        var inn = SeedPersonas.Get("coffee").Inn;
        var before = (await insights.GetCashflowAsync(inn, CancellationToken.None)).Forecast;

        var loan = await DisburseAsync("coffee", ProductCode.Express, 800_000, 24);
        var after = (await insights.GetCashflowAsync(inn, CancellationToken.None)).Forecast;

        // Деньги на счёте сразу, а через месяц — первый платёж в прогнозе
        Assert.Equal(before.History[^1].Balance + 800_000, after.History[^1].Balance);
        Assert.Contains(after.Forecast, p => p.Outflows.Any(o => o.Name == $"Платёж по кредиту К-{Assert.Single(Loans(inn)).Number}" && o.Amount == loan.Decision!.Offer!.MonthlyPayment));
    }

    [Fact]
    public async Task Approval_does_not_free_up_debt_capacity()
    {
        // В работе и после одобрения платёж по заявке один и тот же — по стрессовой ставке.
        // Иначе одобрение снижало бы нагрузку, и калькулятор сразу предлагал бы ещё кредит сверх порога DSCR
        var insights = new CompanyInsightsService(_gateway, new CashflowForecaster(), new DecisionEngine(), _clock, _repository, loans: _repository.Loans);
        var inn = SeedPersonas.Get("coffee").Inn;
        var request = new LoanRequest(ProductCode.Growth, 1_500_000, 24, false, false);

        var express = await SubmitAsync("coffee", ProductCode.Express, 800_000, 24);
        var inProgress = await insights.SimulateAsync(inn, request, CancellationToken.None);
        await RunPipelineAsync(express.Id);
        Assert.Equal(ApplicationStatus.Approved, express.Status);
        var approved = await insights.SimulateAsync(inn, request, CancellationToken.None);

        Assert.True(approved.MaxAmountByDscr <= inProgress.MaxAmountByDscr, $"после одобрения {approved.MaxAmountByDscr}, в работе {inProgress.MaxAmountByDscr}");
    }

    [Fact]
    public async Task Application_in_progress_for_another_product_is_counted_before_its_decision()
    {
        var insights = new CompanyInsightsService(_gateway, new CashflowForecaster(), new DecisionEngine(), _clock, _repository, loans: _repository.Loans);
        var inn = SeedPersonas.Get("coffee").Inn;
        var request = new LoanRequest(ProductCode.Growth, 1_500_000, 24, false, false);
        var alone = await insights.SimulateAsync(inn, request, CancellationToken.None);

        // Экспресс подан, но конвейер его ещё не прошёл: решения нет, а платёж по нему уже возможен
        var express = await SubmitAsync("coffee", ProductCode.Express, 1_000_000, 24);
        Assert.Equal(ApplicationStatus.Submitted, express.Status);
        var together = await insights.SimulateAsync(inn, request, CancellationToken.None);

        Assert.True(together.Dscr < alone.Dscr, $"DSCR {together.Dscr} при заявке в работе, {alone.Dscr} без неё");
        Assert.True(together.MaxAmountByDscr < alone.MaxAmountByDscr);
    }

    [Fact]
    public async Task Four_eyes_threshold_counts_client_debt_in_the_bank_after_the_deal()
    {
        // 45 млн — меньше порога 50 млн, но у завода уже выдан экспресс 5 млн: долг в банке после сделки 50 млн
        await DisburseAsync("factory", ProductCode.Express, 5_000_000, 36);
        var app = await SubmitAsync("factory", ProductCode.Secured, 45_000_000, 120);
        await RunPipelineAsync(app.Id);
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);

        await _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер Е. Волкова", "Залог покрывает", CancellationToken.None);

        Assert.Equal(ApplicationStatus.ManualReview, app.Status);
        Assert.Equal("Андеррайтер Е. Волкова", app.PendingDecision!.ProposedBy);
    }

    [Fact]
    public async Task Calculator_does_not_count_open_application_for_the_same_product()
    {
        var insights = new CompanyInsightsService(_gateway, new CashflowForecaster(), new DecisionEngine(), _clock, _repository, loans: _repository.Loans);
        var inn = SeedPersonas.Get("factory").Inn;
        var request = new LoanRequest(ProductCode.Secured, 55_000_000, 120, true, false, SeedPersonas.FactoryPledge);
        var before = await insights.SimulateAsync(inn, request, CancellationToken.None);

        // Заявка завода у аналитика — тот же продукт: калькулятор считает ту же сделку, а не вторую
        await SubmitAsync("factory", ProductCode.Secured, 55_000_000, 120);
        var after = await insights.SimulateAsync(inn, request, CancellationToken.None);

        Assert.Equal(before.Dscr, after.Dscr);
        Assert.Equal(before.Outcome, after.Outcome);
        Assert.Equal(before.MaxAmountByDscr, after.MaxAmountByDscr);
        Assert.Equal(before.Limit, after.Limit);
        // Сюжет завода: залоговая сделка — к аналитику, DSCR пропускает всю сумму (а не 1,3 млн, как при «самой себе» в долгах)
        Assert.Equal(Outcome.ManualReview, after.Outcome);
        Assert.True(after.MaxAmountByDscr >= 55_000_000, $"лимит по DSCR {after.MaxAmountByDscr:N0}");
    }

    [Fact]
    public async Task Two_parallel_applications_for_different_products_do_not_exceed_dscr_together()
    {
        var insights = new CompanyInsightsService(_gateway, new CashflowForecaster(), new DecisionEngine(), _clock, _repository, loans: _repository.Loans);
        var standalone = await insights.SimulateAsync(SeedPersonas.Get("coffee").Inn, new LoanRequest(ProductCode.Growth, 6_000_000, 36, false, false), CancellationToken.None);

        // Обе заявки поданы до решения по любой из них; конвейер решает «На развитие», пока экспресс ещё в работе
        var express = await SubmitAsync("coffee", ProductCode.Express, 4_000_000, 36);
        var growth = await SubmitAsync("coffee", ProductCode.Growth, 6_000_000, 36);
        await RunPipelineAsync(growth.Id);
        Assert.Equal(ApplicationStatus.Submitted, express.Status);

        Assert.True(growth.Decision!.MaxAmountByDscr < standalone.MaxAmountByDscr,
            $"лимит по DSCR {growth.Decision.MaxAmountByDscr:N0} при заявке в работе, {standalone.MaxAmountByDscr:N0} без неё");
        Assert.True(growth.Decision.Limit <= standalone.Limit);
    }

    [Fact]
    public async Task Radar_does_not_offer_a_second_overdraft_and_reports_the_active_one()
    {
        var insights = new CompanyInsightsService(_gateway, new CashflowForecaster(), new DecisionEngine(), _clock, _repository, loans: _repository.Loans);
        var inn = SeedPersonas.Get("coffee").Inn;
        Assert.NotNull((await insights.GetCashflowAsync(inn, CancellationToken.None)).Offer);

        var overdraft = await DisburseAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        var insight = await insights.GetCashflowAsync(inn, CancellationToken.None);

        Assert.Null(insight.Offer);
        Assert.Equal($"К-{Assert.Single(Loans(inn), l => l.ApplicationId == overdraft.Id).Number}", insight.ActiveOverdraft?.Number);
    }

    [Fact]
    public async Task Same_idempotency_key_with_different_body_is_an_error()
    {
        await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12, key: "k-2");
        await Assert.ThrowsAsync<DomainException>(() => SubmitAsync("coffee", ProductCode.Express, 4_000_000, 36, key: "k-2"));
    }

    [Fact]
    public async Task Underwriter_counter_offer_is_rechecked_by_engine_for_dscr()
    {
        var app = await SubmitAsync("factory", ProductCode.Secured, 55_000_000, 120);
        await RunPipelineAsync(app.Id);

        // Та же сумма на 5 лет вместо 10: платёж почти вдвое выше — поток завода его не покрывает
        var error = await Assert.ThrowsAsync<DomainException>(() => _service.DecideAsync(app.Id, UnderwriterVerdict.CounterOffer, "Андеррайтер", null,
            CancellationToken.None, new UnderwriterTerms(55_000_000, 60, null)));
        Assert.Contains("DSCR", error.Message);
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);
    }

    [Fact]
    public async Task Underwriter_approval_sees_obligations_that_appeared_after_automatic_assessment()
    {
        var app = await SubmitAsync("factory", ProductCode.Secured, 55_000_000, 120);
        await RunPipelineAsync(app.Id);
        // Пока заявка ждала аналитика, завод подал ещё одну — на развитие
        await SubmitAsync("factory", ProductCode.Growth, 20_000_000, 60);

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер", null, CancellationToken.None));
        Assert.Contains("лимит", error.Message);
    }

    [Fact]
    public async Task Underwriter_rate_is_not_below_risk_price()
    {
        var app = await SubmitAsync("factory", ProductCode.Secured, 55_000_000, 120);
        await RunPipelineAsync(app.Id);

        // 19% — в старом коридоре (база 20% − 2 п. п.), но ниже цены риска завода (база + надбавка по EL)
        var error = await Assert.ThrowsAsync<DomainException>(() => _service.DecideAsync(app.Id, UnderwriterVerdict.CounterOffer, "Андеррайтер", null,
            CancellationToken.None, new UnderwriterTerms(40_000_000, 120, 0.19m)));
        Assert.Contains("цены риска", error.Message);
    }

    [Fact]
    public async Task Underwriter_cannot_approve_on_terms_other_than_requested()
    {
        var app = await SubmitAsync("factory", ProductCode.Secured, 55_000_000, 120);
        await RunPipelineAsync(app.Id);
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);

        await Assert.ThrowsAsync<DomainException>(() =>
            _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер", null, CancellationToken.None, new UnderwriterTerms(10_000_000, 24, null)));
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);

        await _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер", null, CancellationToken.None);
        Assert.Equal(55_000_000, app.Decision!.Offer!.Amount);
    }
}
