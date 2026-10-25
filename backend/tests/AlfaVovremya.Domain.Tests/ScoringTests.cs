using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;

namespace AlfaVovremya.Domain.Tests;

public class ScorecardModelTests
{
    private readonly ScorecardModel _model = ScorecardModel.Embedded;

    [Fact]
    public void Trained_scorecard_is_embedded_with_version_and_metrics_sane()
    {
        Assert.StartsWith("scorecard-", _model.Version);
        Assert.Equal(7, _model.Features.Count);
        Assert.All(_model.Features, f => Assert.True(f.Iv > 0.02, $"{f.Name}: IV {f.Iv} — признак почти ничего не различает"));
    }

    [Theory]
    [InlineData("business_age_months")]
    [InlineData("dscr")]
    public void Points_grow_monotonically_where_risk_falls(string feature)
    {
        var points = _model.Feature(feature).Bins.Select(b => b.Points).ToList();
        Assert.Equal(points.OrderBy(p => p), points);
    }

    [Theory]
    [InlineData("overdue_30_12m")]
    [InlineData("inquiries_30d")]
    [InlineData("mass_address")]
    public void Points_fall_monotonically_where_risk_grows(string feature)
    {
        var points = _model.Feature(feature).Bins.Select(b => b.Points).ToList();
        Assert.Equal(points.OrderByDescending(p => p), points);
    }

    [Fact]
    public void Score_scale_matches_pdo_definition()
    {
        // 600 баллов = шансы 20:1, +40 баллов = шансы вдвое лучше
        Assert.Equal(1 / 21.0, _model.PdFromScore(600), 6);
        Assert.Equal(1 / 41.0, _model.PdFromScore(640), 6);
        Assert.Equal(RiskClass.A, _model.GradeFor(0.015));
        Assert.Equal(RiskClass.D, _model.GradeFor(0.2));
    }

    [Fact]
    public void Every_model_feature_has_an_implementation()
    {
        var scorecard = Scorecard.Default;
        Assert.Same(_model, scorecard.Model);
    }
}

public class DebtCapacityTests
{
    private static readonly DateOnly Today = new(2026, 10, 20);
    private readonly DecisionEngine _engine = new();

    [Fact]
    public void Counter_offer_variants_all_pass_dscr_and_pd_policy()
    {
        var p = SeedPersonas.Get("logistics").Snapshot(FixedTimeProvider.Default);
        var decision = _engine.Decide(p, new LoanRequest(ProductCode.Growth, 25_000_000, 36, false, false), Today);

        Assert.Equal(Outcome.CounterOffer, decision.Outcome);
        Assert.True(decision.Requested!.Dscr < 1, "на запрошенных 25 млн поток не покрывает платежи");
        Assert.NotEmpty(decision.Alternatives!);
        var growth = ProductCatalog.Get(ProductCode.Growth);
        Assert.All(decision.Alternatives!, a =>
        {
            // Порог DSCR один для всех: обеспечение не увеличивает поток бизнеса
            Assert.True(a.Dscr >= (double)CreditPolicy.MinDscr - 0.01, a.Title);
            var lgd = CreditPolicy.Lgd(new LoanRequest(ProductCode.Growth, a.Offer.Amount, a.Offer.TermMonths, false, a.Umbrella));
            Assert.True(CreditPolicy.WithinManual(growth, a.Pd, lgd), a.Title);
        });
        // Основной вариант — на запрошенный срок, остальные дают больше денег
        var main = decision.Alternatives![0];
        Assert.Equal(36, main.Offer.TermMonths);
        Assert.Equal(decision.Offer, main.Offer);
        Assert.All(decision.Alternatives.Skip(1), a => Assert.True(a.Offer.Amount > main.Offer.Amount));
    }

    [Fact]
    public void Longer_term_gives_more_money_but_guarantee_does_not_inflate_capacity()
    {
        var p = SeedPersonas.Get("logistics").Snapshot(FixedTimeProvider.Default);
        var decision = _engine.Decide(p, new LoanRequest(ProductCode.Growth, 25_000_000, 36, false, false), Today);
        Assert.Contains(decision.Alternatives!, a => a.Offer.TermMonths > 36);
        // Ограничение — поток бизнеса (DSCR). Поручительство снижает потери банка, но не увеличивает поток,
        // поэтому вариант «с поручительством» больше денег не даёт и не предлагается
        Assert.DoesNotContain(decision.Alternatives!, a => a.Umbrella);
        var withUmbrella = _engine.Decide(p, new LoanRequest(ProductCode.Growth, 25_000_000, 36, false, true), Today);
        Assert.InRange(withUmbrella.MaxAmountByDscr, decision.MaxAmountByDscr - 300_000m, decision.MaxAmountByDscr + 300_000m);
    }

    [Fact]
    public void Umbrella_is_not_offered_to_retail_okved_47()
    {
        var p = SeedPersonas.Get("retail").Snapshot(FixedTimeProvider.Default);
        var decision = _engine.Decide(p, new LoanRequest(ProductCode.Express, 2_000_000, 24, false, true), Today);
        Assert.DoesNotContain(decision.Alternatives ?? [], a => a.Umbrella);
        Assert.Contains(decision.Advice, a => a.Contains("ОКВЭД 47"));
    }

    [Fact]
    public void Decision_passport_carries_model_and_policy_versions()
    {
        var p = SeedPersonas.Get("coffee").Snapshot(FixedTimeProvider.Default);
        var decision = _engine.Decide(p, new LoanRequest(ProductCode.Overdraft, 450_000, 12, false, false), Today);
        Assert.Equal(ScorecardModel.Embedded.Version, decision.ModelVersion);
        Assert.Equal(CreditPolicy.Version, decision.PolicyVersion);
        Assert.InRange(decision.Pd, 0.001, 0.06);
        Assert.True(decision.Dscr >= 1.25);
        Assert.True(decision.MaxAmountByDscr >= 450_000);
    }

    [Fact]
    public void Smaller_loan_never_gets_higher_pd()
    {
        var p = SeedPersonas.Get("retail").Snapshot(FixedTimeProvider.Default);
        var big = _engine.Decide(p, new LoanRequest(ProductCode.Express, 3_000_000, 24, false, false), Today);
        var small = _engine.Decide(p, new LoanRequest(ProductCode.Express, 500_000, 24, false, false), Today);
        Assert.True(small.Pd <= big.Pd);
        Assert.True(small.Dscr > big.Dscr);
    }
}

public class StopRuleTests
{
    private static readonly DateOnly Today = new(2026, 10, 20);
    private readonly DecisionEngine _engine = new();

    public static TheoryData<string, string> Flags => new()
    {
        { "bankrupt", "банкротстве" },
        { "suspended", "приостановила операции" },
        { "fssp", "ФССП" },
    };

    [Theory]
    [MemberData(nameof(Flags))]
    public void Registry_red_flags_reject_with_reason(string flag, string expected)
    {
        var p = SeedPersonas.Get("coffee").Snapshot(FixedTimeProvider.Default);
        var flags = flag switch
        {
            "bankrupt" => p.Flags with { Bankrupt = true },
            "suspended" => p.Flags with { AccountsSuspended = true },
            _ => p.Flags with { EnforcementDebt = 5_000_000 },
        };
        var decision = _engine.Decide(p with { Flags = flags }, new LoanRequest(ProductCode.Overdraft, 450_000, 12, false, false), Today);
        Assert.Equal(Outcome.Rejected, decision.Outcome);
        Assert.Contains(decision.StopFactors, s => s.Contains(expected));
    }

    [Fact]
    public void Small_enforcement_debt_is_not_a_stop_factor()
    {
        var p = SeedPersonas.Get("coffee").Snapshot(FixedTimeProvider.Default);
        var decision = _engine.Decide(p with { Flags = p.Flags with { EnforcementDebt = 50_000 } }, new LoanRequest(ProductCode.Overdraft, 450_000, 12, false, false), Today);
        Assert.Equal(Outcome.Approved, decision.Outcome);
    }
}
