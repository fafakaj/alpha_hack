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
        // Стрессовая ставка овердрафта: 24% + надбавка при PD 12% ((12% × 45% − 0,9%) × 1,5 = 6,75 п. п.) + 1 п. п. = 31,75%;
        // с комиссией 1% — 32,75% годовых от лимита: 1 млн → 27 291,67 ₽ в месяц
        var request = new LoanRequest(ProductCode.Overdraft, 1_000_000, 12, false, false);
        Assert.Equal(27_291.67m, CreditPolicy.DebtService(Overdraft, request, 1_000_000, 12));
    }

    [Theory]
    // FTP 15% + стоимость риска через цикл (та же, что в NPV business/model.py) + капитал 12% × 20% / (1 − 25%) = 3,2%.
    // Овердрафт: риск 2,8% от лимита (при дефолте лимит выбран полностью) на задолженность при загрузке 35% — 8 п. п.,
    // минус комиссия 1% / 35%
    [InlineData(ProductCode.Overdraft, 0.028, 0.2334)]
    [InlineData(ProductCode.Express, 0.035, 0.2170)]
    [InlineData(ProductCode.Growth, 0.025, 0.2070)]
    [InlineData(ProductCode.Secured, 0.015, 0.1970)]
    public void Breakeven_rate_follows_business_model(ProductCode code, double costOfRisk, double expected)
    {
        var product = ProductCatalog.Get(code);
        Assert.Equal(costOfRisk, (double)product.CostOfRisk, 4);
        Assert.Equal(expected, (double)CreditPolicy.BreakevenRate(product), 4);
    }

    [Fact]
    public void Overdraft_risk_is_on_the_whole_limit()
    {
        // Задолженность при загрузке 35% — треть лимита, а к дефолту лимит выбран полностью: риск на задолженность ×1/0,35
        var withoutRisk = CreditPolicy.BreakevenRate(Overdraft with { CostOfRisk = 0 });
        Assert.Equal(0.08, (double)(CreditPolicy.BreakevenRate(Overdraft) - withoutRisk), 4);
    }

    [Fact]
    public void Every_product_rate_covers_breakeven()
    {
        Assert.All(ProductCatalog.All, p => Assert.True(p.BaseRate >= CreditPolicy.BreakevenRate(p),
            $"{p.Name}: ставка {p.BaseRate:P2} ниже безубыточной {CreditPolicy.BreakevenRate(p):P2}"));
    }
}
