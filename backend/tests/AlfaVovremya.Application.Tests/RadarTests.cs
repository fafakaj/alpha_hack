using AlfaVovremya.Domain.Common;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;

namespace AlfaVovremya.Application.Tests;

public class RadarTests
{
    /// <summary>Демо может пройти в любой день: предложение из радара не должно упираться в контроферту.</summary>
    [Fact]
    public async Task Radar_offer_is_auto_approved_on_any_demo_day()
    {
        var clock = new FixedTimeProvider();
        var service = new CompanyInsightsService(new FakeBorrowerGateway(clock), new CashflowForecaster(), new DecisionEngine(), clock);
        var offers = 0;
        for (var day = 0; day < 70; day++)
        {
            clock.Now = FixedTimeProvider.Default.AddDays(day);
            foreach (var persona in SeedPersonas.All)
            {
                var insight = await service.GetCashflowAsync(persona.Inn, CancellationToken.None);
                if (insight.Offer is null) continue;
                offers++;
                Assert.Equal(Outcome.Approved, insight.Offer.Decision.Outcome);
                Assert.True(insight.Offer.Amount <= insight.Offer.Decision.Limit);
            }
        }
        Assert.True(offers > 0, "радар ни разу не сработал — персоны перестали показывать сюжет");
    }
}

public class SimulatorConsistencyTests
{
    [Fact]
    public async Task Simulator_for_client_of_other_bank_says_statement_is_needed_like_the_pipeline()
    {
        var clock = new FixedTimeProvider();
        var service = new CompanyInsightsService(new FakeBorrowerGateway(clock), new CashflowForecaster(), new DecisionEngine(), clock);
        var retail = await service.SimulateAsync(SeedPersonas.Get("retail").Inn, new LoanRequest(ProductCode.Express, 1_000_000, 24, false, false), CancellationToken.None);
        var coffee = await service.SimulateAsync(SeedPersonas.Get("coffee").Inn, new LoanRequest(ProductCode.Express, 1_000_000, 24, false, false), CancellationToken.None);

        Assert.True(retail.NeedsStatement);
        Assert.Equal(CompanyInsightsService.StatementAdvice, retail.Advice[0]);
        Assert.False(coffee.NeedsStatement);
    }

    [Theory]
    [InlineData(ProductCode.Growth, 500_000, 24, "Сумма")] // минимум «На развитие» — 1 млн
    [InlineData(ProductCode.Express, 1_000_000, 120, "Срок")]
    public async Task Simulator_refuses_terms_the_product_does_not_allow_like_the_application(ProductCode product, decimal amount, int term, string field)
    {
        var clock = new FixedTimeProvider();
        var service = new CompanyInsightsService(new FakeBorrowerGateway(clock), new CashflowForecaster(), new DecisionEngine(), clock);

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            service.SimulateAsync(SeedPersonas.Get("coffee").Inn, new LoanRequest(product, amount, term, false, false), CancellationToken.None));
        Assert.StartsWith(field, error.Message);
    }

    // Простые типы, а не LoanRequest: иначе при поиске тестов три случая видны как один, и число тестов двоится
    [Theory]
    // Экспресс без залога: калькулятор не может показать ставку «под залог», которую нельзя подать
    [InlineData(ProductCode.Express, 1_000_000, 24, true, true, "выдаётся без залога")]
    // Залог без вида и оценки: лимит по LTV не посчитать — как в заявке
    [InlineData(ProductCode.Growth, 5_000_000, 36, true, false, "Укажите вид и оценочную стоимость залога")]
    [InlineData(ProductCode.Secured, 20_000_000, 60, false, false, "Укажите вид и оценочную стоимость залога")]
    public async Task Simulator_checks_collateral_like_the_application(ProductCode product, decimal amount, int term, bool collateral, bool valued, string error)
    {
        var request = new LoanRequest(product, amount, term, collateral, false, valued ? new Pledge(CollateralType.Equipment, 3_000_000) : null);
        var clock = new FixedTimeProvider();
        var service = new CompanyInsightsService(new FakeBorrowerGateway(clock), new CashflowForecaster(), new DecisionEngine(), clock);

        var refused = await Assert.ThrowsAsync<DomainException>(() => service.SimulateAsync(SeedPersonas.Get("coffee").Inn, request, CancellationToken.None));
        Assert.Contains(error, refused.Message);
    }
}
