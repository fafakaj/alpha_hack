using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;

namespace AlfaVovremya.Domain.Tests;

public class InnTests
{
    [Theory]
    [InlineData("7704301663")]
    [InlineData("165552601875")]
    public void Valid_inn_is_accepted(string value) => Assert.Equal(value, new Inn(value).Value);

    [Theory]
    [InlineData("7704301664")]
    [InlineData("165552601876")]
    [InlineData("12345")]
    [InlineData("77043016ab")]
    [InlineData("")]
    public void Invalid_inn_is_rejected(string value) => Assert.Throws<DomainException>(() => new Inn(value));

    [Fact]
    public void Twelve_digit_inn_is_individual_entrepreneur() => Assert.True(new Inn("165552601875").IsIndividualEntrepreneur);
}

public class StatusTransitionTests
{
    public static TheoryData<ApplicationStatus, ApplicationStatus> Forbidden => new()
    {
        { ApplicationStatus.Submitted, ApplicationStatus.Approved },
        { ApplicationStatus.Rejected, ApplicationStatus.Approved },
        { ApplicationStatus.Disbursed, ApplicationStatus.Cancelled },
        { ApplicationStatus.Approved, ApplicationStatus.Disbursed },
        { ApplicationStatus.Signing, ApplicationStatus.Cancelled },
    };

    [Theory]
    [MemberData(nameof(Forbidden))]
    public void Forbidden_transitions_throw(ApplicationStatus from, ApplicationStatus to) =>
        Assert.Throws<DomainException>(() => StatusTransitions.EnsureAllowed(from, to));

    [Fact]
    public void Every_status_has_transition_rules()
    {
        foreach (var status in Enum.GetValues<ApplicationStatus>())
            _ = StatusTransitions.CanMove(status, ApplicationStatus.Cancelled);
    }
}

public class LoanApplicationTests
{
    private static readonly ConsentSet AllConsents = new(true, true, true);
    private static readonly DateTimeOffset Now = FixedTimeProvider.Default;

    private static LoanApplication Submit(ProductCode product = ProductCode.Express, decimal amount = 1_000_000, int term = 12, ConsentSet? consents = null) =>
        LoanApplication.Submit(new Inn("7704301663"), product, amount, term, "Оборудование", false, false, consents ?? AllConsents, ApplicationSource.Manual, "Тест", null, Now);

    [Fact]
    public void Submit_requires_all_consents() =>
        Assert.Throws<DomainException>(() => Submit(consents: new ConsentSet(true, false, true)));

    [Fact]
    public void Submit_checks_product_limits() =>
        Assert.Throws<DomainException>(() => Submit(amount: 50_000_000));

    [Fact]
    public void Submit_writes_history_and_raises_event()
    {
        var app = Submit();
        Assert.Equal(ApplicationStatus.Submitted, app.Status);
        Assert.Single(app.History);
        Assert.IsType<ApplicationStatusChanged>(Assert.Single(app.DomainEvents));
    }

    [Fact]
    public void Client_cannot_accept_offer_before_decision()
    {
        var app = Submit();
        Assert.Throws<DomainException>(() => app.AcceptOffer("Клиент", Now));
    }

    [Fact]
    public void Missing_turnover_data_moves_to_need_info_and_statement_resumes()
    {
        var app = Submit();
        app.StartValidation(Now);
        app.CompleteValidation(SeedPersonas.Get("retail").Account, Now); // клиент другого банка: оборотов по РКО нет
        Assert.Equal(ApplicationStatus.NeedInfo, app.Status);

        app.AttachDocument(new ApplicationDocument(Guid.NewGuid(), "выписка.pdf", "application/pdf", 10, DocumentKind.BankStatement, Now), "Клиент", Now);
        Assert.Equal(ApplicationStatus.Validation, app.Status);
        app.CompleteValidation(SeedPersonas.Get("retail").Account, Now); // клиент другого банка: оборотов по РКО нет
        Assert.Equal(ApplicationStatus.Enrichment, app.Status);
    }
}

public class DecisionEngineTests
{
    private static readonly DateOnly Today = new(2026, 10, 20);
    private readonly DecisionEngine _engine = new();

    // Сюжеты персон из seed/personas.json — те же, что в демо-сценарии фронта
    [Theory]
    [InlineData("coffee", ProductCode.Overdraft, 450_000, 12, false, Outcome.Approved)]
    [InlineData("logistics", ProductCode.Growth, 25_000_000, 36, false, Outcome.CounterOffer)]
    [InlineData("construction", ProductCode.Express, 3_000_000, 24, false, Outcome.Rejected)]
    [InlineData("retail", ProductCode.Express, 1_000_000, 24, false, Outcome.Approved)]
    [InlineData("factory", ProductCode.Secured, 55_000_000, 120, true, Outcome.ManualReview)]
    public void Persona_gets_expected_outcome(string persona, ProductCode product, decimal amount, int term, bool collateral, Outcome expected)
    {
        var p = SeedPersonas.Get(persona);
        var decision = _engine.Decide(p.Snapshot(FixedTimeProvider.Default), new LoanRequest(product, amount, term, collateral, false), Today);
        Assert.Equal(expected, decision.Outcome);
    }

    [Fact]
    public void Young_business_rejection_has_stop_factor_and_plan()
    {
        var p = SeedPersonas.Get("construction");
        var decision = _engine.Decide(p.Snapshot(FixedTimeProvider.Default), new LoanRequest(ProductCode.Express, 3_000_000, 24, false, false), Today);
        Assert.Contains(decision.StopFactors, s => s.StartsWith("Срок бизнеса"));
        Assert.Contains(decision.Advice, a => a.StartsWith("Вернитесь через"));
        Assert.Null(decision.Offer);
    }

    [Fact]
    public void Umbrella_guarantee_halves_expected_loss_but_not_pd_or_dscr_threshold()
    {
        var request = new LoanRequest(ProductCode.Growth, 5_000_000, 36, false, false);
        var guaranteed = request with { Umbrella = true };
        // Поручительство уменьшает потери банка (LGD), а не вероятность дефолта и не поток бизнеса
        Assert.Equal(CreditPolicy.ExpectedLoss(0.06, request) / 2, CreditPolicy.ExpectedLoss(0.06, guaranteed), 6);
        var growth = ProductCatalog.Get(ProductCode.Growth);
        Assert.Equal(CreditPolicy.MaxPdManual(growth, request), CreditPolicy.MaxPdManual(growth, guaranteed));
        Assert.Equal(CreditPolicy.MinDscrFor(request), CreditPolicy.MinDscrFor(guaranteed));
        // Ставка — по ожидаемым потерям: при PD 6% поручительство снижает надбавку
        Assert.True(CreditPolicy.RateFor(growth, 0.06, guaranteed) < CreditPolicy.RateFor(growth, 0.06, request));
    }

    [Fact]
    public void Approval_that_relies_on_unverified_guarantee_goes_to_analyst()
    {
        var growth = ProductCatalog.Get(ProductCode.Growth);
        var request = new LoanRequest(ProductCode.Growth, 5_000_000, 36, false, true);
        var pd = growth.MaxPdAuto * 1.5; // без поручительства EL выше аппетита, с ним — в аппетите
        Assert.False(CreditPolicy.AutoAllowed(growth, request with { Umbrella = false }, pd));
        Assert.True(CreditPolicy.NeedsGuaranteeCheck(growth, request, pd));
    }

    [Fact]
    public void Stress_rate_is_not_below_the_highest_rate_an_approved_client_can_get()
    {
        foreach (var product in ProductCatalog.All)
        {
            var request = new LoanRequest(product.Code, product.MinAmount, product.MinTerm, false, false);
            Assert.True(CreditPolicy.StressRate(product, request) > CreditPolicy.RateFor(product, product.MaxPdManual, request), product.Name);
        }
    }

    [Fact]
    public void Risk_premium_covers_expected_loss_above_base_rate_for_every_grade()
    {
        var request = new LoanRequest(ProductCode.Express, 1_000_000, 24, false, false);
        foreach (var pd in new[] { 0.01, 0.03, 0.06, 0.10, 0.12 })
            Assert.True((double)CreditPolicy.RiskPremium(pd, request) >= CreditPolicy.ExpectedLoss(pd, request) - CreditPolicy.ElInBaseRate, $"PD {pd}");
    }

    [Fact]
    public void Overdraft_is_priced_as_interest_on_used_limit_not_as_annuity()
    {
        var overdraft = ProductCatalog.Get(ProductCode.Overdraft);
        var offer = DecisionEngine.MakeOffer(overdraft, 500_000, 12, 0.20m);
        // Платёж — проценты за месяц при выбранном лимите (8 333,33 ₽) и комиссия за лимит (416,67 ₽), не аннуитет
        Assert.Equal(8_333.33m, offer.MonthlyPayment - offer.LimitFeePerMonth);
        Assert.Equal(100_000m, offer.Overpayment - offer.LimitFeePerYear);
    }

    [Fact]
    public void Same_risk_gives_different_outcomes_for_different_products()
    {
        var p = SeedPersonas.Get("factory").Snapshot(FixedTimeProvider.Default);
        var express = _engine.Decide(p, new LoanRequest(ProductCode.Express, 3_000_000, 24, false, false), Today);
        var secured = _engine.Decide(p, new LoanRequest(ProductCode.Secured, 55_000_000, 120, true, false), Today);
        // Заёмщик один и тот же, а политика продуктов разная: мелкий кредит — автоматом, крупный залоговый — к аналитику
        Assert.Equal(Outcome.Approved, express.Outcome);
        Assert.Equal(Outcome.ManualReview, secured.Outcome);
    }
}

public class CashflowTests
{
    [Fact]
    public void Coffee_shop_radar_sees_gap_within_a_month()
    {
        var p = SeedPersonas.Get("coffee");
        var forecast = new CashflowForecaster().Build(p.Inn, p.Registration.Industry, p.Account, new DateOnly(2026, 10, 20));
        Assert.NotNull(forecast.Gap);
        Assert.InRange(forecast.Gap!.DaysAhead, 1, 30);
        Assert.True(forecast.Gap.SuggestedLimit >= forecast.Gap.Amount);
    }

    [Fact]
    public void Forecast_is_deterministic_and_ends_history_at_todays_balance()
    {
        var p = SeedPersonas.Get("retail");
        var a = new CashflowForecaster().Build(p.Inn, p.Registration.Industry, p.Account, new DateOnly(2026, 10, 20));
        var b = new CashflowForecaster().Build(p.Inn, p.Registration.Industry, p.Account, new DateOnly(2026, 10, 20));
        Assert.Equal(a.MonthlyTurnover, b.MonthlyTurnover);
        Assert.Equal(p.Account.BalanceToday, Math.Round(a.History[^1].Balance, 2));
    }
}
