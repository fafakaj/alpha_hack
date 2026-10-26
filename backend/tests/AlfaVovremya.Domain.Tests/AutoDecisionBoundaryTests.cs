using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;

namespace AlfaVovremya.Domain.Tests;

/// <summary>
/// Контрпредложение — тоже решение без человека: клиент принимает его и получает деньги. Поэтому оно проходит те же
/// проверки, что и одобрение: лимит авторешения продукта, аппетит по ожидаемым потерям и проверку поручительства.
/// </summary>
public class AutoDecisionBoundaryTests
{
    private static readonly DateOnly Today = new(2026, 10, 20);
    private readonly DecisionEngine _engine = new();

    private Decision Decide(string persona, LoanRequest request) =>
        _engine.Decide(SeedPersonas.Get(persona).Snapshot(FixedTimeProvider.Default), request, Today);

    [Fact]
    public void Secured_counter_offer_above_auto_limit_goes_to_analyst()
    {
        // Залог недвижимости за 120 млн (до 84 млн по LTV), просим 70 млн: поток завода тянет меньше,
        // а у залогового продукта лимит авторешения 0 — любую сумму смотрит аналитик
        var decision = Decide("factory", new LoanRequest(ProductCode.Secured, 70_000_000, 120, true, false, new Pledge(CollateralType.RealEstate, 120_000_000)));

        Assert.Equal(Outcome.ManualReview, decision.Outcome);
        Assert.NotNull(decision.Offer);
        Assert.True(decision.Offer!.Amount < 70_000_000);
        Assert.Contains(decision.Advice, a => a.Contains("принимает кредитный аналитик: по продукту «Инвестиционный под залог» каждую сделку смотрит аналитик", StringComparison.Ordinal));
    }

    /// <summary>Срок решения — одна правда: каталог, совет движка, трекер и лента берут его из продукта.</summary>
    [Fact]
    public void Analyst_review_time_comes_from_the_product()
    {
        var secured = Decide("factory", new LoanRequest(ProductCode.Secured, 55_000_000, 120, true, false, new Pledge(CollateralType.RealEstate, 95_000_000)));
        var growth = Decide("factory", new LoanRequest(ProductCode.Growth, 30_000_000, 60, false, false));

        Assert.Equal(Outcome.ManualReview, secured.Outcome);
        Assert.Equal("3–5 рабочих дней", ProductCatalog.Get(ProductCode.Secured).ReviewTime);
        Assert.Equal(ProductCatalog.Get(ProductCode.Secured).DecisionTime, ProductCatalog.Get(ProductCode.Secured).ReviewTime);
        Assert.Contains(secured.Advice, a => a.Contains("Обычно это занимает 3–5 рабочих дней", StringComparison.Ordinal));
        Assert.DoesNotContain(secured.Advice, a => a.Contains("1 рабочего дня", StringComparison.Ordinal));
        Assert.Equal(Outcome.ManualReview, growth.Outcome);
        Assert.Contains(growth.Advice, a => a.Contains($"Обычно это занимает {CreditProduct.AnalystTime}", StringComparison.Ordinal));
    }

    [Fact]
    public void Longer_term_variant_above_auto_limit_is_not_offered_automatically()
    {
        // «Вся сумма 30 млн на 36 мес.» при лимите авторешения «На развитие» 10 млн
        var decision = Decide("factory", new LoanRequest(ProductCode.Growth, 30_000_000, 12, false, false));

        Assert.DoesNotContain(decision.Alternatives ?? [], a => decision.Outcome == Outcome.CounterOffer && a.Offer.Amount > 10_000_000);
    }

    [Fact]
    public void Auto_limit_counts_client_obligations_in_the_bank()
    {
        // Экспресс 2 млн сам по себе в лимите авторешения (5 млн), но у клиента уже овердрафт 4 млн:
        // вместе 6 млн — без человека столько не выдаём. Платёж по овердрафту мал, DSCR не мешает
        var request = new LoanRequest(ProductCode.Express, 2_000_000, 36, false, false);
        var overdraft = new BankExposure(ProductCode.Overdraft, 4_000_000, 5_000, "A-1");
        var borrower = SeedPersonas.Get("coffee").Snapshot(FixedTimeProvider.Default);

        var alone = _engine.Decide(borrower, request, Today);
        var together = _engine.Decide(borrower, request, Today, [overdraft]);

        Assert.Equal(Outcome.Approved, alone.Outcome);
        Assert.Equal(Outcome.ManualReview, together.Outcome);
        Assert.Contains(together.Advice, a => a.Contains("вместе с текущими обязательствами клиента в банке (4 млн ₽) — 6 млн ₽", StringComparison.Ordinal));
    }

    public static TheoryData<string, ProductCode, decimal, int> Requests()
    {
        var data = new TheoryData<string, ProductCode, decimal, int>();
        foreach (var persona in SeedPersonas.All.Select(p => p.Id))
        foreach (var product in ProductCatalog.All)
        foreach (var amount in new[] { product.MinAmount * 2, product.MaxAmount / 4, product.MaxAmount })
            data.Add(persona, product.Code, amount, product.MinTerm);
        return data;
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void Every_automatic_offer_is_within_auto_limit_and_loss_appetite(string persona, ProductCode code, decimal amount, int term)
    {
        var product = ProductCatalog.Get(code);
        var collateral = product.Collateral == CollateralPolicy.Required;
        var request = new LoanRequest(code, amount, term, collateral, false, collateral ? new Pledge(CollateralType.RealEstate, amount * 2) : null);
        var decision = Decide(persona, request);
        if (decision.Outcome is not (Outcome.Approved or Outcome.CounterOffer)) return;

        foreach (var offer in new[] { decision.Offer! }.Concat((decision.Alternatives ?? []).Select(a => a.Offer)))
            Assert.True(offer.Amount <= product.AutoDecisionLimit, $"{decision.Outcome}: {offer.Amount:N0} при лимите авторешения {product.AutoDecisionLimit:N0}");
        foreach (var a in decision.Alternatives ?? [])
        {
            var variant = request with { Amount = a.Offer.Amount, TermMonths = a.Offer.TermMonths, Umbrella = a.Umbrella };
            Assert.True(CreditPolicy.ExpectedLoss(a.Pd, variant) <= CreditPolicy.MaxElAuto(product) + 1e-4,
                $"вариант «{a.Title}»: EL {CreditPolicy.ExpectedLoss(a.Pd, variant):P2} выше аппетита {CreditPolicy.MaxElAuto(product):P2}");
            Assert.False(a.Umbrella, $"вариант «{a.Title}» с поручительством без подтверждения Корпорацией МСП");
        }
    }
}
