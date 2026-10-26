using AlfaVovremya.Application.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;

namespace AlfaVovremya.Application.Tests;

/// <summary>
/// Выписка за сезон не растягивается на год, поток берётся из выписки, а выписка сверяется с отчётностью.
/// Ковалёв (retail): выписка апрель–сентябрь — пик сезона; настоящий оборот за год по профилю — 16,9 млн.
/// </summary>
public class StatementSeasonTests
{
    private static readonly DateOnly Today = new(2026, 10, 20);
    private static readonly Persona Retail = SeedPersonas.Get("retail");

    private static StatementSummary RetailSummary() =>
        new StatementParser().Parse(DemoStatement.Build(Retail.Registration, Retail.Account, Today), Retail.Inn);

    private static EnrichmentSnapshot WithStatement(StatementSummary summary, decimal revenue) =>
        Retail.Snapshot(FixedTimeProvider.Default) with
        {
            Account = summary.ToAccountProfile(),
            Statements = new FinancialStatements(revenue, Retail.Statements.RevenuePrevYear),
        };

    [Fact]
    public void Peak_season_statement_is_not_stretched_to_a_year()
    {
        var summary = RetailSummary();
        var stretched = summary.AvgMonthlyInflow * 12;
        var trueAnnual = Retail.Account.AnnualIncome();

        // Раньше месяцы вне выписки брали по среднему — 21,9 млн; теперь по худшему месяцу выписки
        Assert.InRange(stretched, 21_000_000m, 23_000_000m);
        Assert.InRange(summary.AnnualInflow, trueAnnual, stretched * 0.9m);
        Assert.Equal(summary.AnnualInflow, summary.ToAccountProfile().AnnualIncome(), 0);
    }

    [Fact]
    public void Account_flow_comes_from_statement_not_from_bureau_payments()
    {
        var summary = RetailSummary();
        var profile = summary.ToAccountProfile();

        Assert.True(summary.AnnualMonthlyCfads < summary.MonthlyCfads, "поток за сезон приведён к году");
        // Платежи из БКИ к потоку выписки не добавляются: свои платежи по кредитам выписка уже вернула
        Assert.Equal(summary.AnnualMonthlyCfads, DebtCapacity.MonthlyCfadsByAccount(profile, 0));
        Assert.Equal(summary.AnnualMonthlyCfads, DebtCapacity.MonthlyCfadsByAccount(profile, 250_000));
    }

    [Fact]
    public void Turnover_variation_uses_only_months_of_the_statement()
    {
        var profile = RetailSummary().ToAccountProfile();
        var forecast = new CashflowForecaster().Build(Retail.Inn, Retail.Registration.Industry, profile, Today);

        Assert.Equal([4, 5, 6, 7, 8, 9], profile.ObservedMonths!.Order());
        Assert.Equal(6, forecast.ObservedTurnover!.Count);
    }

    [Fact]
    public void Demo_statement_opening_balance_is_not_negative()
    {
        var summary = RetailSummary();
        Assert.True(summary.OpeningBalance >= 0, $"начальный остаток {summary.OpeningBalance:N0}");
        Assert.Equal(summary.OpeningBalance + summary.TotalInflow - summary.TotalOutflow, summary.ClosingBalance, 0);
    }

    [Fact]
    public void Statement_far_above_reported_revenue_goes_to_analyst_with_reason()
    {
        var summary = RetailSummary();
        var request = new LoanRequest(ProductCode.Express, 1_000_000, 24, false, false);
        var engine = new DecisionEngine();

        // Декларация 15,6 млн: выписка за год ≈ 18,5 млн — в пределах 1,3×, сюжет ИП не меняется
        var plausible = engine.Decide(WithStatement(summary, Retail.Statements.RevenueLastYear), request, Today);
        // Декларация 10 млн: выписка больше в 1,85 раза — выписку сверяет аналитик
        var suspicious = engine.Decide(WithStatement(summary, 10_000_000), request, Today);

        Assert.Equal(Outcome.Approved, plausible.Outcome);
        Assert.Equal(Outcome.ManualReview, suspicious.Outcome);
        Assert.Contains(suspicious.Advice, a => a.Contains("больше выручки по декларации", StringComparison.Ordinal));
    }
}
