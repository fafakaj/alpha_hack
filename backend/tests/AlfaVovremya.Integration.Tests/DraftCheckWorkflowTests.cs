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
        Assert.Equal(DraftGates.Types.Count, result.Previous.Count);
        Assert.All(result.Previous, row => Assert.True(row.IsStale && row.Revision == originalRevision));
        Assert.DoesNotContain(result.Items, row => row.IsStale);
        Assert.Contains(result.Items, row => row.Gate == "DOCS_READY" && row.Status == CheckStatus.Warning);
        await Assert.ThrowsAsync<DomainException>(() => drafts.SendAsync(agent, inn, draft.Id, ct));
        var sent = await drafts.SendAsync(agent, inn, draft.Id, ct, true);
        Assert.Equal(ApplicationStatus.AwaitingClient, sent.Status);
        Assert.Contains(sent.History, ev => ev.Note?.Contains("DOCS_READY", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task J17_R8_only_client_approval_changes_access_and_requeues_the_mandate_gate()
    {
        var ct = TestContext.Current.CancellationToken;
        await postgres.ResetAsync();
        var clock = new FixedTimeProvider();
        await using var services = postgres.CreateServices(clock);
        await using var scope = services.CreateAsyncScope();
        var s = scope.ServiceProvider;
        var agent = StubAgentDirectory.Sokolova;
        var inn = SeedPersonas.Get("coffee").Inn;
        var grants = s.GetRequiredService<AgentMandateService>();
        var rights = MandateRights.ViewApplications | MandateRights.PrepareApplications;
        var grant = await grants.RequestAsync(agent, inn, rights, 30, ct);
        await grants.ConfirmAsync(inn, grant.Id, "Клиент", ct);
        var originalUntil = grant.ValidUntil;
        var draft = await s.GetRequiredService<AgentDraftService>().CreateAsync(agent, inn,
            new DraftTerms(ProductCode.Express, 800_000, 24, "Оборот", false, false), null, ct);
        await s.GetRequiredService<DemoDraftChecks>().CompleteAsync(draft, ct);
        var store = s.GetRequiredService<IDraftCheckStore>();
        var before = await store.ReadAsync(draft, ct);
        await grants.RequestRenewalAsync(agent, grant.Id, 14, ct);
        var request = Assert.IsType<MandateRenewal>(grant.RenewalAt(clock.Now));
        Assert.Equal(originalUntil, grant.ValidUntil);
        Assert.Equal(rights, grant.Rights);
        Assert.Equal(before.Token, (await store.ReadAsync(draft, ct)).Token);
        await grants.DecideRenewalAsync(inn, grant.Id, request.Id, false, "Клиент", ct);
        Assert.Equal(originalUntil, grant.ValidUntil);
        Assert.Equal(before.Token, (await store.ReadAsync(draft, ct)).Token);
        await grants.RequestRenewalAsync(agent, grant.Id, 14, ct);
        await Assert.ThrowsAsync<StaleVersionException>(() => grants.DecideRenewalAsync(inn, grant.Id, request.Id, true, "Клиент", ct));
        var current = Assert.IsType<MandateRenewal>(grant.RenewalAt(clock.Now));
        await grants.DecideRenewalAsync(inn, grant.Id, current.Id, true, "Клиент", ct);
        Assert.Equal(originalUntil.AddDays(14), grant.ValidUntil);
        Assert.Equal(rights, grant.Rights);
        Assert.Null(grant.RenewalAt(clock.Now));
        var after = await store.ReadAsync(draft, ct);
        Assert.Equal("MANDATE_VALID", Assert.Single(after.Items, row => row.Status == CheckStatus.Queued).Gate);
        foreach (var row in before.Items.Where(row => row.Gate != "MANDATE_VALID"))
            Assert.Equal(row.Version, after.Items.Single(c => c.Gate == row.Gate).Version);

        clock.Now = clock.Now.AddDays(1);
        var aged = await store.ReadAsync(draft, ct);
        Assert.Equal(DraftGates.Types.Count - 1, aged.Items.Count(c => c.IsStale));
        Assert.DoesNotContain(aged.Items, c => c.Gate == "MANDATE_VALID" && c.IsStale);
    }

}
