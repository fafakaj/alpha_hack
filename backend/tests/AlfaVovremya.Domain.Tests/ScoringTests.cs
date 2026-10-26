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
        // Откалиброванная шкала из scorecard.json: BaseScore баллов = шансы BaseOdds:1, +PDO баллов = шансы вдвое лучше
        var scale = _model.Scale;
        Assert.Equal(1 / (scale.BaseOdds + 1), _model.PdFromScore(scale.BaseScore), 6);
        var doubled = _model.PdFromScore(scale.BaseScore + (int)Math.Round(scale.Pdo));
        Assert.Equal(2 * scale.BaseOdds * Math.Pow(2, (Math.Round(scale.Pdo) - scale.Pdo) / scale.Pdo), (1 - doubled) / doubled, 4);
        // Калибровка не уводит шкалу далеко от номинальной (600 = 20:1, PDO 40)
        Assert.InRange(scale.BaseOdds, 15, 30);
        Assert.InRange(scale.Pdo, 30, 50);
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
        Assert.True(decision.Dscr < 1, "на запрошенных 25 млн поток не покрывает платежи");
        Assert.NotEmpty(decision.Alternatives!);
        var growth = ProductCatalog.Get(ProductCode.Growth);
        Assert.All(decision.Alternatives!, a =>
        {
            Assert.True(a.Dscr >= (double)CreditPolicy.MinDscr - 0.01, a.Title);
            Assert.True(a.Pd <= CreditPolicy.MaxPdManual(growth, new LoanRequest(ProductCode.Growth, 0, 36, false, a.Umbrella)), a.Title);
        });
        // Основной вариант — на запрошенный срок, остальные дают больше денег
        var main = decision.Alternatives![0];
        Assert.Equal(36, main.Offer.TermMonths);
        Assert.Equal(decision.Offer, main.Offer);
        Assert.All(decision.Alternatives.Skip(1), a => Assert.True(a.Offer.Amount > main.Offer.Amount));
    }

    [Fact]
    public void Longer_term_gives_more_money_within_the_same_dscr()
    {
        var p = SeedPersonas.Get("logistics").Snapshot(FixedTimeProvider.Default);
        var decision = _engine.Decide(p, new LoanRequest(ProductCode.Growth, 25_000_000, 36, false, false), Today);
        var main = decision.Alternatives![0];
        Assert.Contains(decision.Alternatives!, a => a.Offer.TermMonths > 36 && a.Offer.Amount > main.Offer.Amount);
    }

    [Fact]
    public void Guarantee_keeps_dscr_threshold_but_lowers_stress_rate_and_raises_dscr_cap()
    {
        // Порог DSCR один для всех, но платёж считается по стрессовой ставке — цене риска, а она зависит от LGD
        var p = SeedPersonas.Get("logistics").Snapshot(FixedTimeProvider.Default);
        var growth = ProductCatalog.Get(ProductCode.Growth);
        var plain = new LoanRequest(ProductCode.Growth, 25_000_000, 36, false, false);
        var guaranteed = plain with { Umbrella = true };

        Assert.Equal(CreditPolicy.MinDscrFor(plain), CreditPolicy.MinDscrFor(guaranteed));
        Assert.True(CreditPolicy.StressRate(growth, guaranteed) < CreditPolicy.StressRate(growth, plain));
        Assert.True(_engine.Decide(p, guaranteed, Today).MaxAmountByDscr > _engine.Decide(p, plain, Today).MaxAmountByDscr);
    }

    [Theory]
    [InlineData("coffee", ProductCode.Overdraft, 3_000_000, 12)] // потолок — 30% оборота, PD низкий: поручительство ничего не меняет
    [InlineData("coffee", ProductCode.Express, 5_000_000, 36)]
    [InlineData("logistics", ProductCode.Growth, 25_000_000, 36)] // потолок по потоку: поручительство снижает стрессовую ставку
    [InlineData("logistics", ProductCode.Express, 5_000_000, 24)]
    [InlineData("construction", ProductCode.Overdraft, 2_000_000, 12)]
    public void Umbrella_advice_only_when_guarantee_lowers_rate_or_raises_limit(string persona, ProductCode product, int amount, int term)
    {
        var p = SeedPersonas.Get(persona).Snapshot(FixedTimeProvider.Default);
        var plain = new LoanRequest(product, amount, term, false, false);
        var guaranteed = plain with { Umbrella = true };
        var decision = _engine.Decide(p, plain, Today);
        var withGuarantee = _engine.Decide(p, guaranteed, Today);

        var catalog = ProductCatalog.Get(product);
        // Ставку сравниваем с офертой: клиенту предложено именно это, а не запрошенная сумма
        var atOffer = decision.Offer is { } offer ? guaranteed with { Amount = offer.Amount, TermMonths = offer.TermMonths } : guaranteed;
        var lowerRate = decision.Offer is { } o
            && CreditPolicy.RateFor(catalog, _engine.Decide(p, atOffer, Today).Pd, atOffer) < o.Rate;
        var moreAmount = decision.Limit < amount && withGuarantee.Limit > decision.Limit;
        var expected = decision.Outcome is Outcome.CounterOffer or Outcome.ManualReview
            && CreditPolicy.UmbrellaAvailable(p.Registration, catalog) && (lowerRate || moreAmount);
        var advice = decision.Advice.Where(a => a.Contains("поручительств", StringComparison.Ordinal) && !a.Contains("недоступно", StringComparison.Ordinal)).ToList();

        Assert.True(expected == (advice.Count > 0), $"{decision.Outcome}, ставка ниже: {lowerRate}, сумма больше: {moreAmount}; советы: {string.Join(" | ", decision.Advice)}");
        // Совет называет то, что поручительство действительно даёт, а не обещает его в общем виде
        foreach (var a in advice)
        {
            Assert.DoesNotContain("госпрограммы", a);
            Assert.Equal(lowerRate, a.Contains("ставка", StringComparison.Ordinal));
            Assert.Equal(moreAmount, a.Contains("можно взять до", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Counter_offer_variants_go_by_ascending_term_after_main_one()
    {
        // Клиент читает варианты сверху вниз: сначала запрошенный срок, дальше — длиннее
        var p = SeedPersonas.Get("logistics").Snapshot(FixedTimeProvider.Default);
        var decision = _engine.Decide(p, new LoanRequest(ProductCode.Growth, 25_000_000, 36, false, false), Today);
        var terms = decision.Alternatives!.Select(a => a.Offer.TermMonths).ToList();

        Assert.True(terms.Count >= 3, string.Join(", ", terms));
        Assert.Equal(36, terms[0]);
        Assert.Equal(terms.Order(), terms);
        Assert.Equal(decision.Offer, decision.Alternatives![0].Offer);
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

/// <summary>
/// Совпадение Python ↔ .NET: ml/train.py выгружает 300 заявок «вне времени» с баллом и PD, посчитанными при обучении.
/// Движок на тех же значениях признаков обязан дать ровно те же балл и PD — иначе модель в проде не та, что проверяли.
/// </summary>
public class ScorecardParityTests
{
    private sealed record ParityCase(Dictionary<string, double?> Features, int Score, double Pd);

    private sealed record ParityFile(string Version, List<ParityCase> Cases);

    private static ParityFile Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "scorecard_parity.json");
        return System.Text.Json.JsonSerializer.Deserialize<ParityFile>(File.ReadAllText(path), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
    }

    [Fact]
    public void Engine_reproduces_python_score_and_pd_for_every_control_case()
    {
        var model = ScorecardModel.Embedded;
        var parity = Load();
        Assert.Equal(model.Version, parity.Version);
        Assert.True(parity.Cases.Count >= 300);
        foreach (var c in parity.Cases)
        {
            var score = model.Scale.BasePoints + model.Features.Sum(f => f.PointsFor(c.Features[f.Name]).Points);
            Assert.Equal(c.Score, score);
            Assert.Equal(c.Pd, model.PdFromScore(score), 6);
        }
    }

    [Fact]
    public void No_credit_history_does_not_earn_points_for_discipline()
    {
        var overdue = ScorecardModel.Embedded.Feature("overdue_30_12m");
        Assert.True(overdue.PointsFor(null).Points <= overdue.PointsFor(0).Points);
        Assert.True(overdue.PointsFor(2).Points < overdue.PointsFor(1).Points, "два и больше просрочек — отдельный, худший бин");
    }

    [Fact]
    public void Psi_is_near_zero_on_the_training_distribution_and_grows_on_a_shifted_one()
    {
        var distribution = ScorecardModel.Embedded.ScoreDistribution!;
        var parity = Load().Cases.Select(c => c.Score).ToList();
        Assert.True(distribution.Psi(parity) < 0.1, "контрольные заявки из того же распределения");
        var shifted = parity.Select(s => s - 60).ToList();
        Assert.True(distribution.Psi(shifted) > 0.25, "сдвиг на 60 баллов вниз — сильный дрейф");
    }

    [Fact]
    public void Psi_on_six_applications_is_not_blown_up_by_empty_bins()
    {
        var distribution = ScorecardModel.Embedded.ScoreDistribution!;
        var median = (int)distribution.Edges[distribution.Edges.Count / 2];
        // 6 заявок с одним баллом: 9 корзин из 10 пусты. С эпсилон 1e-6 каждая пустая давала ~1,15 и PSI ~6
        Assert.InRange(distribution.Psi(Enumerable.Repeat(median, 6).ToList()), 0.1, 2);
    }
}
