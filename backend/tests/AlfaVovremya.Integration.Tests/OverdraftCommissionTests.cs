using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Integration.Tests;

public sealed class OverdraftCommissionTests
{
    [Fact]
    public async Task Legacy_limit_is_replaced_by_actual_draws_with_cumulative_rounding()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection)
            .AddInterceptors(SqliteInvariantDecimals.Instance).Options;
        await using var db = new AppDbContext(options, Options.Create(new PipelineOptions()));
        await db.Database.EnsureCreatedAsync(ct);
        var at = DateTimeOffset.UtcNow;
        var agent = new AgentRef("agent-1", "Агент", "Брокер");
        var application = LoanApplication.CreateDraft(new Inn("165552601875"), agent,
            new DraftTerms(ProductCode.Overdraft, 300_000, 12, "Оборотные средства", false, false), null, at);
        var offer = DecisionEngine.MakeOffer(ProductCatalog.Get(ProductCode.Overdraft), 300_000, 12, 0.24m);
        var loan = Loan.Open(application.Id, application.CompanyInn, ProductCode.Overdraft, agent.Id, offer, at);
        db.Applications.Add(application);
        db.Loans.Add(loan);
        db.AgentCommissions.Add(AgentCommission.ForDraw(application.Id, agent.Id, Guid.NewGuid(), 1, 0, 300_000, at));
        await db.SaveChangesAsync(ct);

        var repository = new EfAgentRepository(db);
        Assert.Empty(await repository.ListCommissionsAsync(agent.Id, ct));
        Assert.Equal(0m, loan.OverdraftInterestPerDay());
        var first = loan.Draw(1m, LoanActor.System, at.AddMinutes(1), "first");
        loan.Draw(1m, LoanActor.System, at.AddMinutes(1), "first");
        await db.SaveChangesAsync(ct);
        var commission = Assert.Single(await repository.ListCommissionsAsync(agent.Id, ct));
        Assert.Equal((first.Id, first.At, 1m, 0.01m), (commission.Id, commission.AccruedAt, commission.BaseAmount, commission.Amount));

        loan.Draw(10_001m, LoanActor.System, at.AddMinutes(2), "second");
        await db.SaveChangesAsync(ct);
        Assert.Equal(6.58m, loan.OverdraftInterestPerDay());
        loan.Pay(10_000m, LoanActor.System, at.AddMinutes(3));
        await db.SaveChangesAsync(ct);
        Assert.Equal(2m, loan.PrincipalOutstanding);
        Assert.Equal(0m, loan.OverdraftInterestPerDay());
        var rows = await repository.ListCommissionsAsync(null, ct);
        Assert.Equal(2, rows.Count);
        Assert.Equal(50.01m, rows.Sum(c => c.Amount));
        Assert.Empty(await repository.ListCommissionsAsync("other-agent", ct));
    }
}
