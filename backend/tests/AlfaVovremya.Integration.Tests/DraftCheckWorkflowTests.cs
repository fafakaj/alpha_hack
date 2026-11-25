using AlfaVovremya.Application.Agents;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using AlfaVovremya.TestKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

[Collection(PostgresCollection.Name)]
public sealed class DraftCheckWorkflowTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Edit_supersedes_old_work_and_only_current_acknowledged_checks_allow_sending()
    {
        var ct = TestContext.Current.CancellationToken;
        await postgres.ResetAsync();
        await using var services = postgres.CreateServices(new FixedTimeProvider());
        await using var scope = services.CreateAsyncScope();
        var s = scope.ServiceProvider;
        var agent = StubAgentDirectory.Sokolova;
        var inn = SeedPersonas.Get("coffee").Inn;
        var grants = s.GetRequiredService<AgentMandateService>();
        var grant = await grants.RequestAsync(agent, inn, MandateRights.All, 30, ct);
        await grants.ConfirmAsync(inn, grant.Id, "Клиент", ct);

        var drafts = s.GetRequiredService<AgentDraftService>();
        var terms = new DraftTerms(ProductCode.Express, 800_000, 24, "Ремонт", false, false);
        var draft = await drafts.CreateAsync(agent, inn, terms, null, ct);
        var checks = s.GetRequiredService<IDraftCheckStore>();
        Assert.Equal(DraftGates.Types.Count, (await checks.ReadAsync(draft, ct)).Items.Count);
        await Assert.ThrowsAsync<DraftChecksPendingException>(() => drafts.SendAsync(agent, inn, draft.Id, ct, true));

        var originalRevision = draft.DraftRevision;
        await drafts.UpdateAsync(agent, inn, draft.Id, terms with { TermMonths = 36 }, draft.DraftRevision, ct);
        var db = s.GetRequiredService<AppDbContext>();
        var superseded = await db.DraftChecks.AsNoTracking()
            .Where(c => c.ApplicationId == draft.Id && c.Revision == originalRevision).ToListAsync(ct);
        Assert.Equal(DraftGates.Types.Count, superseded.Count);
        Assert.All(superseded, row => Assert.Equal(CheckStatus.Superseded, row.Status));

        await s.GetRequiredService<DemoDraftChecks>().CompleteAsync(draft, ct);
        var result = await checks.ReadAsync(draft, ct);
        Assert.Equal(draft.DraftRevision, result.Revision);
        Assert.Contains(result.Items, row => row.Gate == "DOCS_READY" && row.Status == CheckStatus.Warning);
        await Assert.ThrowsAsync<DomainException>(() => drafts.SendAsync(agent, inn, draft.Id, ct));
        var sent = await drafts.SendAsync(agent, inn, draft.Id, ct, true);
        Assert.Equal(ApplicationStatus.AwaitingClient, sent.Status);
        Assert.Contains(sent.History, ev => ev.Note?.Contains("DOCS_READY", StringComparison.Ordinal) == true);
    }
}
