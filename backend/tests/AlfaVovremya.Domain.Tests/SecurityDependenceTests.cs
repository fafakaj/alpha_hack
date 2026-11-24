using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;

namespace AlfaVovremya.Domain.Tests;

/// <summary>
/// Залог и поручительство в заявке — со слов клиента: в авторешении они не подтверждены. Если решение с ними
/// и без них разное (исход, сумма, ставка, лимит), его принимает аналитик — он проверит залог и поручительство.
/// </summary>
public class SecurityDependenceTests
{
    private static readonly DateOnly Today = new(2026, 10, 20);
    private readonly DecisionEngine _engine = new();

    private Decision Decide(string persona, LoanRequest request) =>
        _engine.Decide(SeedPersonas.Get(persona).Snapshot(FixedTimeProvider.Default), request, Today);

    [Fact]
    public void Approval_that_holds_only_with_guarantee_goes_to_analyst()
    {
        var withGuarantee = Decide("logistics", new LoanRequest(ProductCode.Growth, 8_000_000, 60, false, true));

        Assert.Equal(Outcome.ManualReview, withGuarantee.Outcome);
        Assert.Contains(withGuarantee.Advice, a => a.Contains("поручительства", StringComparison.Ordinal) && a.Contains("аналитик", StringComparison.Ordinal));
    }

    [Fact]
    public void Approval_that_holds_only_with_optional_pledge_goes_to_analyst()
    {
        var withPledge = Decide("logistics", new LoanRequest(ProductCode.Growth, 8_000_000, 36, true, false, new Pledge(CollateralType.Equipment, 50_000_000)));

        Assert.Equal(Outcome.ManualReview, withPledge.Outcome);
        Assert.Contains(withPledge.Advice, a => a.Contains("решение зависит от залога — нужна проверка", StringComparison.Ordinal));
    }

    [Fact]
    public void Guarantee_that_changes_nothing_keeps_automatic_approval()
    {
        // Кофейня проходит и без поручительства на тех же условиях — проверять нечего
        var decision = Decide("coffee", new LoanRequest(ProductCode.Overdraft, 450_000, 12, false, true));

        Assert.Equal(Outcome.Approved, decision.Outcome);
    }

    public static TheoryData<string, ProductCode, decimal, int, bool> Requests()
    {
        var data = new TheoryData<string, ProductCode, decimal, int, bool>();
        foreach (var persona in SeedPersonas.All.Select(p => p.Id))
        foreach (var product in ProductCatalog.All.Where(p => p.Collateral != CollateralPolicy.Required))
        foreach (var amount in new[] { product.MinAmount * 2, product.MaxAmount / 4, product.MaxAmount / 2, product.MaxAmount })
        foreach (var term in new[] { product.MinTerm, product.MaxTerm }.Distinct()) // у овердрафта срок один: без Distinct — 20 одинаковых случаев
        {
            data.Add(persona, product.Code, amount, term, false); // поручительство
            if (product.Collateral == CollateralPolicy.Optional) data.Add(persona, product.Code, amount, term, true); // залог
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void Automatic_decision_never_depends_on_unverified_pledge_or_guarantee(string persona, ProductCode code, decimal amount, int term, bool pledge)
    {
        var request = pledge
            ? new LoanRequest(code, amount, term, true, false, new Pledge(CollateralType.Equipment, amount * 2))
            : new LoanRequest(code, amount, term, false, true);
        var decision = Decide(persona, request);
        if (decision.Outcome is not (Outcome.Approved or Outcome.CounterOffer)) return;

        var plain = Decide(persona, request with { Collateral = false, Pledge = null, Umbrella = false });
        Assert.Equal(plain.Outcome, decision.Outcome);
        Assert.Equal(plain.Offer?.Amount, decision.Offer?.Amount);
        Assert.Equal(plain.Offer?.Rate, decision.Offer?.Rate);
        Assert.Equal(plain.Limit, decision.Limit);
    }
}
