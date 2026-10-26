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

    private static EnrichmentSnapshot WithStatement(StatementSummary summary, decimal revenue, bool vatPayer = false) =>
        Retail.Snapshot(FixedTimeProvider.Default) with
        {
            Account = summary.ToAccountProfile(),
            Statements = new FinancialStatements(revenue, Retail.Statements.RevenuePrevYear, vatPayer),
        };

    private static readonly LoanRequest Express1M = new(ProductCode.Express, 1_000_000, 24, false, false);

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

    [Fact]
    public void Leasing_paid_from_the_account_stays_in_expenses_and_is_not_returned_to_the_flow()
    {
        // Лизинг не всегда есть в БКИ: если вернуть его в поток, а в знаменателе DSCR его нет, — долг пропадёт из расчёта
        var lease = new StatementOperation(new DateOnly(2026, 6, 10), 120_000, false, "7701000000", "ООО «Лизинг-Финанс»", "Лизинговый платёж по договору 15/24");
        var loan = lease with { Counterparty = "ПАО Банк", Purpose = "Погашение кредита и процентов по договору 7" };

        Assert.False(lease.IsDebtService);
        Assert.True(loan.IsDebtService);
    }

    [Fact]
    public void Vat_payer_statement_is_compared_with_revenue_without_vat()
    {
        // Выручка в отчётности — без НДС, поступления на счёт — с НДС 22%. Отчётность 14 млн: выписка ≈ 18,5 млн
        // больше в 1,32 раза, а без НДС (÷ 1,22 ≈ 15,1 млн) — в 1,08: у плательщика НДС флага нет, на УСН — есть
        var summary = RetailSummary();
        var engine = new DecisionEngine();

        var usn = engine.Decide(WithStatement(summary, 14_000_000), Express1M, Today);
        var vat = engine.Decide(WithStatement(summary, 14_000_000, vatPayer: true), Express1M, Today);

        Assert.Equal(Outcome.ManualReview, usn.Outcome);
        Assert.Equal(Outcome.Approved, vat.Outcome);
    }

    [Fact]
    public void Statement_without_reporting_to_check_it_goes_to_analyst()
    {
        // Молодой бизнес: ни ГИР БО, ни декларации — выписку не с чем сверить, поток держится только на ней
        var decision = new DecisionEngine().Decide(WithStatement(RetailSummary(), 0), Express1M, Today);

        Assert.Equal(Outcome.ManualReview, decision.Outcome);
        Assert.Contains(decision.Advice, a => a.Contains("нет отчётности для сверки выписки", StringComparison.Ordinal));
    }
}
