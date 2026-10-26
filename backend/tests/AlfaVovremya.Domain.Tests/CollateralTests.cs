using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;

namespace AlfaVovremya.Domain.Tests;

/// <summary>Залог: под него банк даёт не больше LTV × оценочная стоимость (недвижимость 70%, оборудование 50%).</summary>
public class CollateralTests
{
    private static readonly DateOnly Today = new(2026, 10, 20);
    private readonly DecisionEngine _engine = new();

    private Decision DecideFactory(decimal amount, Pledge? pledge) =>
        _engine.Decide(SeedPersonas.Get("factory").Snapshot(FixedTimeProvider.Default), new LoanRequest(ProductCode.Secured, amount, 120, true, false, pledge), Today);

    [Fact]
    public void Real_estate_is_lent_against_more_than_equipment()
    {
        Assert.Equal(7_000_000m, new Pledge(CollateralType.RealEstate, 10_000_000).MaxLoan);
        Assert.Equal(5_000_000m, new Pledge(CollateralType.Equipment, 10_000_000).MaxLoan);
        Assert.Throws<DomainException>(() => Pledge.Create(CollateralType.Equipment, 0));
    }

    [Fact]
    public void Pledge_covering_request_does_not_change_outcome()
    {
        var decision = DecideFactory(55_000_000, new Pledge(CollateralType.RealEstate, 95_000_000));

        Assert.Equal(Outcome.ManualReview, decision.Outcome);
        Assert.Equal(66_500_000m, decision.MaxAmountByCollateral);
        Assert.DoesNotContain(decision.Advice, a => a.StartsWith("Сумму ограничивает залог", StringComparison.Ordinal) || a.StartsWith("Укажите вид", StringComparison.Ordinal));
    }

    [Fact]
    public void Amount_above_ltv_gets_counter_offer_within_pledge()
    {
        // Оборудование за 80 млн: до 50% — 40 млн. Поток завода тянет и 55 млн, ограничивает именно залог.
        // Залоговые сделки авторешением не проходят — вариант в пределах залога проверяет аналитик
        var decision = DecideFactory(55_000_000, new Pledge(CollateralType.Equipment, 80_000_000));

        Assert.Equal(Outcome.ManualReview, decision.Outcome);
        Assert.Equal(40_000_000m, decision.MaxAmountByCollateral);
        Assert.Equal(40_000_000m, decision.Offer!.Amount);
        Assert.Equal(40_000_000m, decision.Limit);
        Assert.All(decision.Alternatives!, a => Assert.True(a.Offer.Amount <= 40_000_000m));
        Assert.Contains(decision.Advice, a => a.StartsWith("Сумму ограничивает залог: под оборудование банк даёт до 50", StringComparison.Ordinal));
    }

    [Fact]
    public void Pledge_below_product_minimum_is_stop_factor()
    {
        // 8 млн × 50% = 4 млн — меньше минимума продукта (5 млн)
        var decision = DecideFactory(10_000_000, new Pledge(CollateralType.Equipment, 8_000_000));

        Assert.Equal(Outcome.Rejected, decision.Outcome);
        Assert.Contains(decision.StopFactors, s => s.StartsWith("Залога не хватает: под оборудование стоимостью 8 млн", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(CollateralType.RealEstate, "под недвижимость")]
    [InlineData(CollateralType.Equipment, "под оборудование")]
    public void Pledge_texts_use_accusative_after_pod(CollateralType type, string expected)
    {
        // Падеж после «под» — винительный: «под оборудование», а не «под оборудования»
        var capped = DecideFactory(150_000_000, new Pledge(type, 100_000_000));
        var short_ = DecideFactory(10_000_000, new Pledge(type, 2_000_000));
        var texts = capped.Advice.Concat(short_.StopFactors).Where(t => t.Contains("залог", StringComparison.OrdinalIgnoreCase)).ToList();

        Assert.Contains(texts, t => t.Contains(expected, StringComparison.Ordinal));
        Assert.DoesNotContain(texts, t => t.Contains("под недвижимости", StringComparison.Ordinal) || t.Contains("под оборудования", StringComparison.Ordinal));
    }

    [Fact]
    public void Collateral_without_valuation_is_only_preliminary()
    {
        var decision = DecideFactory(55_000_000, pledge: null);

        Assert.Null(decision.MaxAmountByCollateral);
        Assert.Contains(decision.Advice, a => a.StartsWith("Укажите вид и оценочную стоимость залога", StringComparison.Ordinal));
    }

    [Fact]
    public void Secured_application_cannot_be_submitted_without_valuation()
    {
        var factory = SeedPersonas.Get("factory");
        LoanApplication Submit(Pledge? pledge) => LoanApplication.Submit(
            new Inn(factory.Inn), ProductCode.Secured, 55_000_000, 120, "Модернизация", true, false,
            new ConsentSet(true, true, true), ApplicationSource.Manual, "Клиент", null, FixedTimeProvider.Default, pledge);

        Assert.Throws<DomainException>(() => Submit(null));
        var application = Submit(new Pledge(CollateralType.Equipment, 80_000_000));
        Assert.Equal(CollateralType.Equipment, application.CollateralType);
        Assert.Equal(new Pledge(CollateralType.Equipment, 80_000_000), application.Request.Pledge);
    }

    [Fact]
    public void Pledge_is_ignored_for_loan_without_collateral()
    {
        var retail = SeedPersonas.Get("retail");
        var application = LoanApplication.Submit(
            new Inn(retail.Inn), ProductCode.Express, 1_000_000, 24, "Закупка", false, false,
            new ConsentSet(true, true, true), ApplicationSource.Manual, "Клиент", null, FixedTimeProvider.Default,
            new Pledge(CollateralType.RealEstate, 5_000_000));

        Assert.Null(application.Pledge);
        Assert.Null(application.CollateralValue);
    }
}
