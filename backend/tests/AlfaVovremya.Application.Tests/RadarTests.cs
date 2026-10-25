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
}
