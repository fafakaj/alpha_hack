using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;

namespace AlfaVovremya.Domain.Tests;

public class LimitBreakdownTests
{
    private readonly DecisionEngine _engine = new();
    private static readonly DateOnly Today = new(2026, 10, 20);

    [Fact]
    public void Expensive_property_does_not_replace_business_cashflow()
    {
        var request = new LoanRequest(ProductCode.Secured, 150_000_000, 36, true, false,
            new Pledge(CollateralType.RealEstate, 210_000_000));
        var d = _engine.Decide(SeedPersonas.Get("factory").Snapshot(FixedTimeProvider.Default), request, Today);
        var b = Assert.IsType<LimitBreakdown>(d.Breakdown);
        Assert.Equal(147_000_000m, b.Ceilings.Single(c => c.Code == LimitedBy.Collateral).Amount);
        Assert.Equal(b.Ceilings.Min(c => c.Amount), b.Cap);
        Assert.True(b.Cap < 147_000_000m);
        Assert.Equal(0m, b.AutoLimit);
        Assert.Contains(b.ByTerm, t => t.TermMonths == 120 && t.Amount > b.Cap);
        Assert.Contains(d.Alternatives!, a => a.Offer.TermMonths == 120 && a.Offer.Amount > d.Offer!.Amount);
    }

    [Fact]
    public void Longer_term_can_recover_a_request_below_product_minimum_capacity()
    {
        var request = new LoanRequest(ProductCode.Secured, 5_000_000, 36, true, false,
            new Pledge(CollateralType.RealEstate, 210_000_000));
        var d = _engine.Decide(SeedPersonas.Get("coffee").Snapshot(FixedTimeProvider.Default), request, Today);
        Assert.True(d.Breakdown!.Cap < 5_000_000m);
        Assert.Equal(Outcome.ManualReview, d.Outcome);
        Assert.Equal(5_000_000m, d.Offer!.Amount);
        Assert.Equal(120, d.Offer.TermMonths);
    }

    [Fact]
    public void Longer_terms_include_product_maximum_without_duplicates()
    {
        var p = ProductCatalog.Get(ProductCode.Secured);
        Assert.Equal(new[] { 48, 60, 120 }, CreditPolicy.LongerTerms(p, 36));
        Assert.Equal(new[] { 120 }, CreditPolicy.LongerTerms(p, 84));
        Assert.Empty(CreditPolicy.LongerTerms(p, 120));
    }

    [Fact]
    public void Automatic_limit_subtracts_existing_bank_exposure()
    {
        var p = ProductCatalog.Get(ProductCode.Growth);
        var request = new LoanRequest(p.Code, 12_000_000, 60, false, false);
        var borrower = SeedPersonas.Get("factory").Snapshot(FixedTimeProvider.Default);
        var d = _engine.Decide(borrower, request, Today, [new BankExposure(ProductCode.Express, 4_000_000, 0, "test")]);
        Assert.Equal(4_000_000m, d.Breakdown!.OwnExposure);
        Assert.Equal(Math.Min(6_000_000m, d.Breakdown.Cap), d.Breakdown.AutoLimit);
        var exhausted = _engine.Decide(borrower, request, Today, [new BankExposure(ProductCode.Express, 10_000_000, 0, "test")]);
        Assert.Equal(0m, exhausted.Breakdown!.AutoLimit);
    }

    [Fact]
    public void Every_product_explains_its_cap_on_each_displayed_term()
    {
        foreach (var persona in SeedPersonas.All)
        foreach (var p in ProductCatalog.All)
        {
            var secured = p.Collateral == CollateralPolicy.Required;
            var request = new LoanRequest(p.Code, p.MaxAmount, p.MinTerm, secured, false, secured ? SeedPersonas.FactoryPledge : null);
            var borrower = persona.Snapshot(FixedTimeProvider.Default);
            var b = _engine.Decide(borrower, request, Today).Breakdown!;
            Assert.Equal(b.Ceilings.Min(c => c.Amount), b.Cap);
            Assert.All(b.ByTerm, t => Assert.Equal(t.Amount, _engine.Decide(borrower, request with { TermMonths = t.TermMonths }, Today).Breakdown!.Cap));
            Assert.InRange(b.AutoLimit, 0, b.Cap);
            if (!secured) Assert.DoesNotContain(b.Ceilings, c => c.Code == LimitedBy.Collateral);
        }
    }
}
