using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;

namespace AlfaVovremya.Domain.Tests;

/// <summary>Радар отличает временный разрыв от структурного оттока; DSCR не выше фактического потока по счёту.</summary>
public class CashflowPolicyTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(FixedTimeProvider.Default.DateTime);
    private static readonly IReadOnlyList<decimal> Flat = Enumerable.Repeat(1m, 12).ToList();

    private static AccountProfile Account(decimal balance, decimal dailyIncome, params RecurringPayment[] payments) =>
        new(balance, dailyIncome, Flat, payments, 0, true);

    [Fact]
    public void Temporary_gap_recovers_and_is_not_structural()
    {
        var p = SeedPersonas.Get("coffee");
        var forecast = new CashflowForecaster().Build(p.Inn, p.Registration.Industry, p.Account, Today);

        Assert.NotNull(forecast.Gap);
        Assert.False(forecast.Gap!.Structural);
        Assert.NotNull(forecast.Gap.RecoveryDate);
        // Размер разрыва — худшая точка всего горизонта, а не только первой просадки
        Assert.Equal(-forecast.Forecast.Min(x => x.Balance), forecast.Gap.Amount);
    }

    [Fact]
    public void Outflows_above_income_are_a_structural_outflow()
    {
        // Расходы 1,8 млн в месяц при поступлениях около 1,5 млн: овердрафт такой «разрыв» не закроет
        var account = Account(200_000, 50_000, new RecurringPayment("Зарплата", 1_200_000, 5), new RecurringPayment("Аренда", 600_000, 1));
        var forecast = new CashflowForecaster().Build("structural", Industry.Horeca, account, Today);

        Assert.NotNull(forecast.Gap);
        Assert.True(forecast.Gap!.Structural);
    }

    [Fact]
    public void Cfads_by_account_subtracts_regular_outflows_but_not_bureau_payments()
    {
        var account = Account(0, 50_000, new RecurringPayment("Зарплата", 900_000, 5), new RecurringPayment("Кредит", 100_000, 15),
            new RecurringPayment("УСН", 300_000, 28, [0, 3, 6, 9]));
        // 50 000 × 30,4 − (900 000 + 100 000 + 300 000 × 4 / 12) + 100 000 (платёж из бюро уже в знаменателе DSCR)
        Assert.Equal(1_520_000m - 1_100_000m + 100_000m, DebtCapacity.MonthlyCfadsByAccount(account, 100_000));
        Assert.Equal(120_000m, DebtCapacity.ConservativeCfads(120_000, 520_000));
        Assert.Equal(0m, DebtCapacity.ConservativeCfads(120_000, -50_000));
    }

    [Fact]
    public void Weak_account_flow_lowers_dscr_even_if_industry_margin_looks_fine()
    {
        var p = SeedPersonas.Get("coffee");
        var snapshot = p.Snapshot(FixedTimeProvider.Default);
        var engine = new DecisionEngine();
        var request = new LoanRequest(ProductCode.Express, 800_000, 24, false, false);
        var normal = engine.Decide(snapshot, request, Today);

        // Тот же бизнес, но владелец выводит из оборота ещё 200 тыс. в месяц
        var drained = snapshot with { Account = snapshot.Account with { Recurring = [.. snapshot.Account.Recurring, new RecurringPayment("Вывод", 200_000, 12)] } };
        var weak = engine.Decide(drained, request, Today);

        Assert.True(weak.Dscr < normal.Dscr, $"DSCR должен учитывать фактический поток: {normal.Dscr} → {weak.Dscr}");
    }

    [Fact]
    public void Existing_overdraft_in_our_bank_is_a_stop_factor_for_a_second_one()
    {
        var snapshot = SeedPersonas.Get("coffee").Snapshot(FixedTimeProvider.Default);
        var exposures = new[] { new BankExposure(ProductCode.Overdraft, 450_000, 42_000, "A-1001") };
        var decision = new DecisionEngine().Decide(snapshot, new LoanRequest(ProductCode.Overdraft, 450_000, 12, false, false), Today, exposures);

        Assert.Equal(Outcome.Rejected, decision.Outcome);
        Assert.Contains(decision.StopFactors, s => s.Contains("A-1001"));
    }
}

public class ClientLimitTests
{
    [Fact]
    public void Client_limit_counts_bureau_debt_and_our_own_products()
    {
        var exposures = new List<BankExposure> { new(ProductCode.Overdraft, 500_000, 7_900, "A-1001") };
        // 4 годовых потока по 100 тыс. ₽ в месяц = 4,8 млн; минус 1 млн в БКИ и 0,5 млн овердрафта нашего банка
        Assert.Equal(3_300_000m, CreditPolicy.ClientLimitLeft(100_000, 1_000_000, exposures));
        Assert.Equal(0m, CreditPolicy.ClientLimitLeft(10_000, 1_000_000, exposures));
    }

    [Fact]
    public void Client_limit_never_exceeds_concentration_cap()
    {
        var exposures = new List<BankExposure> { new(ProductCode.Secured, 140_000_000, 2_000_000, "A-1002") };
        Assert.Equal(10_000_000m, CreditPolicy.ClientLimitLeft(50_000_000, 0, exposures));
    }
}
