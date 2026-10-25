using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;

namespace AlfaVovremya.Domain.Tests;

/// <summary>Стресс текущих платежей из БКИ: кредиты с плавающей ставкой проверяются на рост ставки, как и новый кредит.</summary>
public class BureauStressTests
{
    private static readonly DateOnly Today = new(2026, 10, 20);
    private readonly DecisionEngine _engine = new();

    [Fact]
    public void Floating_rate_loan_payment_grows_by_one_point_on_balance()
    {
        // 14 млн × 1 п. п. / 12 = 11 666,67 ₽ в месяц сверх платежа из бюро
        Assert.Equal(791_666.67m, CreditPolicy.StressedPayment(new BureauLoan("Банк", 14_000_000, 780_000, FloatingRate: true)));
        Assert.Equal(780_000m, CreditPolicy.StressedPayment(new BureauLoan("Банк", 14_000_000, 780_000)));
    }

    [Fact]
    public void Floating_rate_lowers_dscr_and_limit_compared_to_fixed()
    {
        var request = new LoanRequest(ProductCode.Secured, 60_000_000, 120, true, false, SeedPersonas.FactoryPledge);
        Decision DecideWith(bool floating)
        {
            var factory = SeedPersonas.Get("factory").Snapshot(FixedTimeProvider.Default);
            var loans = factory.Bureau.Loans.Select(l => l with { FloatingRate = floating }).ToList();
            return _engine.Decide(factory with { Bureau = factory.Bureau with { Loans = loans } }, request, Today);
        }

        var fixedRate = DecideWith(false);
        var floating = DecideWith(true);

        // DSCR в паспорте округлён до сотых: +11,7 тыс. ₽ к платежам его может не сдвинуть, лимит — сдвигает
        Assert.True(floating.Dscr <= fixedRate.Dscr, $"DSCR {floating.Dscr} при плавающей ставке, {fixedRate.Dscr} при фиксированной");
        Assert.True(floating.MaxAmountByDscr < fixedRate.MaxAmountByDscr, $"лимит {floating.MaxAmountByDscr} против {fixedRate.MaxAmountByDscr}");
    }
}
