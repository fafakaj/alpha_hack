using System.Text.Json;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;

namespace AlfaVovremya.Domain.Tests;

/// <summary>Балл и PD в .NET совпадают с тем, что посчитало обучение в Python, на 300 эталонных случаях.</summary>
public class ScorecardParityTests
{
    private sealed record GoldenFile(string Version, List<GoldenCase> Cases);

    private sealed record GoldenCase(Dictionary<string, double?> Features, int Score, double Pd);

    [Fact]
    public void Dotnet_scores_match_python_training_on_golden_cases()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "golden_cases.json");
        var golden = JsonSerializer.Deserialize<GoldenFile>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var model = ScorecardModel.Embedded;
        Assert.Equal(model.Version, golden.Version);
        Assert.Equal(300, golden.Cases.Count);
        Assert.Contains(golden.Cases, c => c.Features["overdue_30_12m"] is null); // есть клиенты без кредитной истории
        foreach (var c in golden.Cases)
        {
            var score = model.Scale.BasePoints + model.Features.Sum(f => f.PointsFor(c.Features[f.Name]).Points);
            Assert.Equal(c.Score, score);
            Assert.InRange(model.PdFromScore(score) - c.Pd, -1e-5, 1e-5);
        }
    }

    [Fact]
    public void Psi_is_zero_for_training_distribution_and_grows_with_shift()
    {
        var dist = ScorecardModel.Embedded.ScoreDistribution!;
        Assert.Equal(10, dist.Shares.Count);
        // Баллы ровно по долям обучения → PSI ≈ 0
        var scores = new List<int>();
        for (var i = 0; i < dist.Shares.Count; i++)
        {
            var value = i == 0 ? (int)dist.Edges[0] - 5 : i == dist.Shares.Count - 1 ? (int)dist.Edges[^1] + 5 : (int)Math.Ceiling((dist.Edges[i - 1] + dist.Edges[i]) / 2);
            scores.AddRange(Enumerable.Repeat(value, (int)Math.Round(dist.Shares[i] * 1000)));
        }
        Assert.InRange(dist.Psi(scores), 0, 0.02);
        // Все заявки в худшем дециле → сильный сдвиг
        Assert.True(dist.Psi(Enumerable.Repeat((int)dist.Edges[0] - 20, 200).ToList()) > 0.25);
    }
}

public class PolicyTests
{
    private static readonly DateOnly Today = new(2026, 10, 20);
    private readonly DecisionEngine _engine = new();

    [Fact]
    public void Policy_is_loaded_from_versioned_json()
    {
        Assert.StartsWith("policy-", CreditPolicy.Version);
        Assert.Equal(4, ProductCatalog.All.Count);
        Assert.Equal(1.25m, CreditPolicy.MinDscr);
    }

    [Fact]
    public void Guarantee_lowers_expected_loss_not_the_risk_estimate()
    {
        var overdraft = ProductCatalog.Get(ProductCode.Overdraft);
        var plain = new LoanRequest(ProductCode.Overdraft, 1_000_000, 12, false, false);
        var guaranteed = plain with { Umbrella = true };
        Assert.Equal(0.6, CreditPolicy.Lgd(plain), 3);
        Assert.Equal(0.3, CreditPolicy.Lgd(guaranteed), 3);
        // PD 8% выше автопорога 6% без обеспечения, но EL = 8% × 0,3 укладывается в порог 6% × 0,6
        Assert.False(CreditPolicy.WithinAuto(overdraft, 0.08, CreditPolicy.Lgd(plain)));
        Assert.True(CreditPolicy.WithinAuto(overdraft, 0.08, CreditPolicy.Lgd(guaranteed)));
        // Потолок PD один для любого обеспечения
        Assert.False(CreditPolicy.WithinManual(overdraft, 0.2, CreditPolicy.Config.Lgd.Floor));
    }

    [Fact]
    public void Collateral_limits_amount_by_ltv_and_reduces_lgd()
    {
        var p = SeedPersonas.Get("factory").Snapshot(FixedTimeProvider.Default);
        var small = _engine.Decide(p, new LoanRequest(ProductCode.Secured, 60_000_000, 84, true, false, 60_000_000), Today);
        Assert.Equal(Outcome.CounterOffer, small.Outcome);
        Assert.True(small.Limit <= 42_000_000, "LTV 70% от залога 60 млн");
        Assert.Contains(small.Advice, a => a.Contains("ограничена залогом"));

        var noValue = _engine.Decide(p, new LoanRequest(ProductCode.Secured, 60_000_000, 84, true, false), Today);
        Assert.Contains(noValue.StopFactors, s => s.Contains("залог"));

        Assert.True(CreditPolicy.Lgd(new LoanRequest(ProductCode.Secured, 60_000_000, 84, true, false, 95_000_000)) < 0.2);
    }

    [Theory]
    [InlineData(ProductCode.Overdraft)]
    [InlineData(ProductCode.Express)]
    [InlineData(ProductCode.Growth)]
    public void Rate_premium_covers_expected_loss_of_every_grade(ProductCode code)
    {
        var product = ProductCatalog.Get(code);
        var request = new LoanRequest(code, 1_000_000, 12, false, false);
        foreach (var grade in Enum.GetValues<RiskClass>())
        {
            var premium = CreditPolicy.RateFor(product, grade, request) - product.BaseRate;
            var extraLoss = (decimal)(CreditPolicy.GradePdCap(grade) * CreditPolicy.Lgd(request) - CreditPolicy.GradePdCap(RiskClass.A) * product.ReferenceLgd);
            Assert.True(premium >= extraLoss - 0.0005m, $"{code} {grade}: надбавка {premium:P2} < доп. потерь {extraLoss:P2}");
            // Стресс для DSCR не ниже ставки своего грейда
            Assert.True(CreditPolicy.StressRate(product, grade, request) > CreditPolicy.RateFor(product, grade, request));
        }
    }

    [Fact]
    public void Overdraft_offer_charges_interest_only_for_days_in_minus()
    {
        var offer = DecisionEngine.MakeOffer(ProductCode.Overdraft, 500_000, 12, 0.19m);
        Assert.True(offer.Revolving);
        Assert.Equal(0, offer.Overpayment);
        Assert.Equal(Math.Round(500_000 * 0.19m / 12, 2), offer.MonthlyPayment);
        Assert.Equal(Math.Round(500_000 * 0.19m / 365, 2), offer.DailyInterest);
        // Для DSCR — проценты плюс погашение лимита за 12 месяцев, а не «платёж по графику»
        Assert.Equal(Math.Round(500_000 * 0.19m / 12 + 500_000m / 12, 2), CreditPolicy.DebtService(ProductCatalog.Get(ProductCode.Overdraft), offer));
    }

    [Fact]
    public void Counter_offer_passport_describes_offered_terms_and_keeps_requested_separately()
    {
        var p = SeedPersonas.Get("logistics").Snapshot(FixedTimeProvider.Default);
        var decision = _engine.Decide(p, new LoanRequest(ProductCode.Growth, 25_000_000, 36, false, false), Today);
        Assert.Equal(Outcome.CounterOffer, decision.Outcome);
        Assert.True(decision.Dscr >= 1.25, "паспорт — по предложенной сумме");
        Assert.NotNull(decision.Requested);
        Assert.True(decision.Requested!.Dscr < 1, "запрошенные 25 млн поток не покрывает");
        Assert.Equal(25_000_000, decision.Requested.Amount);
    }

    [Fact]
    public void Client_without_credit_history_gets_own_category_not_clean_history_points()
    {
        var p = SeedPersonas.Get("retail").Snapshot(FixedTimeProvider.Default);
        Assert.False(p.Bureau.HasCreditHistory);
        var decision = _engine.Decide(p, new LoanRequest(ProductCode.Express, 1_000_000, 24, false, false), Today);
        var reason = Assert.Single(decision.Reasons, r => r.Code == "NO_HISTORY");
        Assert.True(reason.Points < 0);
        Assert.True(reason.Points < ScorecardModel.Embedded.Feature("overdue_30_12m").Bins[0].Points);
    }

    [Fact]
    public void Preliminary_decision_without_turnover_requires_statement()
    {
        var p = SeedPersonas.Get("retail").Snapshot(FixedTimeProvider.Default);
        Assert.False(p.Account.HasStatements);
        var decision = _engine.Decide(p, new LoanRequest(ProductCode.Express, 1_000_000, 24, false, false), Today);
        Assert.Contains(decision.Conditions!, c => c.Contains("выписка"));
    }

    [Fact]
    public void Existing_bureau_payments_are_stressed()
    {
        var p = SeedPersonas.Get("logistics").Snapshot(FixedTimeProvider.Default);
        Assert.Equal(Math.Round(p.Bureau.MonthlyPayments * CreditPolicy.Config.ExistingDebtStress, 2), CreditPolicy.StressedBureauPayments(p.Bureau));
        Assert.True(CreditPolicy.Config.ExistingDebtStress > 1);
    }
}

public class SigningTests
{
    private static readonly DateTimeOffset Now = FixedTimeProvider.Default;

    [Fact]
    public void Signature_requires_digest_of_current_offer()
    {
        var app = LoanApplication.Submit(new Inn("165552601875"), ProductCode.Overdraft, 450_000, 12, "Кассовый разрыв", false, false, new ConsentSet(true, true, true), ApplicationSource.Radar, "Анна", null, Now);
        app.StartValidation(Now);
        app.CompleteValidation(true, Now);
        app.CompleteEnrichment(SeedPersonas.Get("coffee").Snapshot(Now), Now);
        app.ApplyAutomaticDecision(new DecisionEngine().Decide(app.Snapshot!, app.Request, new DateOnly(2026, 10, 20)), Now);
        app.AcceptOffer("Анна", Now);

        Assert.Throws<DomainException>(() => app.Sign("Анна", null, Now));
        Assert.Throws<DomainException>(() => app.Sign("Анна", "0000000000000000", Now));
        app.Sign("Анна", app.OfferDigest(), Now);
        Assert.Equal(ApplicationStatus.Signing, app.Status);
        Assert.Contains(app.History, h => h.Note?.Contains("отпечаток условий") == true);
    }

    [Fact]
    public void Secured_application_needs_collateral_value()
    {
        Assert.Throws<DomainException>(() =>
            LoanApplication.Submit(new Inn("5260913900"), ProductCode.Secured, 60_000_000, 84, "Модернизация", true, false, new ConsentSet(true, true, true), ApplicationSource.Manual, "Марина", null, Now));
    }
}
