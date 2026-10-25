using AlfaVovremya.Domain.Borrowers;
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
        app.CompleteValidation(bankSeesTurnover: false, Now);
        Assert.Equal(ApplicationStatus.NeedInfo, app.Status);

        // Документ без разобранных оборотов (например, PDF) не снимает запрос — нужна выписка 1С/CSV
        var statement = SeedPersonas.Get("retail").Account with { HasStatements = true, Source = AccountDataSource.Statement, StatementMonths = 6 };
        app.AttachDocument(new ApplicationDocument(Guid.NewGuid(), "выписка.txt", "text/plain", 10, DocumentKind.BankStatement, Now), "Клиент", Now, statement);
        Assert.Equal(ApplicationStatus.Validation, app.Status);
        Assert.True(app.HasBankStatement);
        app.CompleteValidation(bankSeesTurnover: false, Now);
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
    [InlineData("factory", ProductCode.Secured, 60_000_000, 84, true, Outcome.ManualReview)]
    public void Persona_gets_expected_outcome(string persona, ProductCode product, decimal amount, int term, bool collateral, Outcome expected)
    {
        var p = SeedPersonas.Get(persona);
        // Залог завода — цех и линия, оценка 95 млн ₽ (как в демо-заявке)
        var decision = _engine.Decide(p.Snapshot(FixedTimeProvider.Default), new LoanRequest(product, amount, term, collateral, false, collateral ? 95_000_000 : null), Today);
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
    public void Umbrella_guarantee_raises_limit_and_lowers_rate()
    {
        var p = SeedPersonas.Get("logistics").Snapshot(FixedTimeProvider.Default);
        var without = _engine.Decide(p, new LoanRequest(ProductCode.Growth, 25_000_000, 36, false, false), Today);
        var with = _engine.Decide(p, new LoanRequest(ProductCode.Growth, 25_000_000, 36, false, true), Today);
        Assert.True(with.Limit >= without.Limit);
        Assert.True(with.Offer!.Rate < without.Offer!.Rate);
    }

    [Fact]
    public void Same_risk_gives_different_outcomes_for_different_products()
    {
        var p = SeedPersonas.Get("factory").Snapshot(FixedTimeProvider.Default);
        var express = _engine.Decide(p, new LoanRequest(ProductCode.Express, 3_000_000, 24, false, false), Today);
        var secured = _engine.Decide(p, new LoanRequest(ProductCode.Secured, 60_000_000, 84, true, false, 95_000_000), Today);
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
