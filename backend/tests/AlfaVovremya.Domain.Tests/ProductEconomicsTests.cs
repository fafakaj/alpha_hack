using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Domain.Tests;

/// <summary>Продукт и бизнес-модель считают одинаково: комиссия овердрафта и безубыточные ставки (business/model.py).</summary>
public class ProductEconomicsTests
{
    private static readonly CreditProduct Overdraft = ProductCatalog.Get(ProductCode.Overdraft);

    [Fact]
    public void Overdraft_offer_includes_limit_fee()
    {
        // Лимит 500 тыс. под 20%: проценты при полной выборке 8 333,33 ₽/мес, комиссия 1% в год — 5 000 ₽, 416,67 ₽/мес
        var offer = DecisionEngine.MakeOffer(Overdraft, 500_000, 12, 0.20m);

        Assert.Equal(5_000m, offer.LimitFeePerYear);
        Assert.Equal(416.67m, offer.LimitFeePerMonth);
        Assert.Equal(8_750m, offer.MonthlyPayment);
        Assert.Equal(105_000m, offer.Overpayment);
    }

    [Fact]
    public void Loan_offer_has_no_limit_fee()
    {
        var offer = DecisionEngine.MakeOffer(ProductCatalog.Get(ProductCode.Express), 1_000_000, 24, 0.225m);
        Assert.Equal(0m, offer.LimitFeePerYear);
        Assert.Equal(0m, offer.LimitFeePerMonth);
    }

    [Fact]
    public void Overdraft_debt_service_includes_limit_fee()
    {
        // Стрессовая ставка овердрафта: 20% + надбавка при PD 12% ((12% × 45% − 0,9%) × 1,5 = 6,75 п. п.) + 1 п. п. = 27,75%;
        // с комиссией 1% — 28,75% годовых от лимита: 1 млн → 23 958,33 ₽ в месяц
        var request = new LoanRequest(ProductCode.Overdraft, 1_000_000, 12, false, false);
        Assert.Equal(23_958.33m, CreditPolicy.DebtService(Overdraft, request, 1_000_000, 12));
    }

    [Theory]
    // FTP 15% + EL при PD = MaxPdAuto + капитал 12% × 20% / (1 − 25%) = 3,2%; овердрафт — минус комиссия 1% / загрузка 35%
    [InlineData(ProductCode.Overdraft, 0.1804)]
    [InlineData(ProductCode.Express, 0.2045)]
    [InlineData(ProductCode.Growth, 0.2000)]
    [InlineData(ProductCode.Secured, 0.1960)]
    public void Breakeven_rate_follows_business_model(ProductCode code, double expected)
    {
        Assert.Equal(expected, (double)CreditPolicy.BreakevenRate(ProductCatalog.Get(code)), 4);
    }

    [Fact]
    public void Every_product_rate_covers_breakeven()
    {
        Assert.All(ProductCatalog.All, p => Assert.True(p.BaseRate >= CreditPolicy.BreakevenRate(p),
            $"{p.Name}: ставка {p.BaseRate:P2} ниже безубыточной {CreditPolicy.BreakevenRate(p):P2}"));
    }
}
