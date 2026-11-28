using AlfaVovremya.Domain.Agents;

namespace AlfaVovremya.Application.Agents;

/// <summary>Сводка по агенту для банка: договор, клиенты с действующим доступом и что начислено по актам.</summary>
public sealed record AgentAgreementStats(
    AgentAgreement Agreement,
    string Name,
    string Organization,
    int ActiveClients,
    int Accruals,
    decimal AccruedTotal,
    decimal CurrentAct,
    DateOnly CurrentActPayoutDue);

/// <summary>Агентские договоры: кто агент юридически, по каким условиям и когда банк платит.</summary>
public sealed class AgentAgreementService(
    IAgentAgreementRepository agreements,
    IAgentRepository agents,
    IAgentDirectory directory,
    TimeProvider clock)
{
    public Task<AgentAgreement?> ForAgentAsync(string agentId, CancellationToken ct) => agreements.FindAsync(agentId, ct);

    public async Task<IReadOnlyDictionary<string, AgentAgreement>> ByAgentAsync(CancellationToken ct) =>
        (await agreements.ListAsync(ct)).ToDictionary(a => a.AgentId);

    /// <summary>Подписать договор, если его ещё нет. Повтор возвращает прежний: один договор на агента.</summary>
    public async Task<AgentAgreement> EnsureAsync(AgentRef agent, string number, DateOnly signedOn, string legalName, string inn, string ogrnip, CancellationToken ct)
    {
        if (await agreements.FindAsync(agent.Id, ct) is { } existing) return existing;
        var agreement = AgentAgreement.Sign(agent, number, signedOn, legalName, inn, ogrnip, clock.GetUtcNow());
        agreements.Add(agreement);
        await agreements.SaveChangesAsync(ct);
        return agreement;
    }

    /// <summary>Договоры агентов-заглушек — при каждом запуске мигратора, независимо от демо-данных. Повтор ничего не меняет.</summary>
    public async Task EnsureStubAgreementsAsync(CancellationToken ct)
    {
        foreach (var (agent, number, signedOn, legalName, inn, ogrnip) in StubAgentDirectory.Agreements)
            await EnsureAsync(agent, number, signedOn, legalName, inn, ogrnip, ct);
    }

    /// <summary>Все агенты банка с договором: для экрана «Агенты» бэк-офиса.</summary>
    public async Task<IReadOnlyList<AgentAgreementStats>> OverviewAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var commissions = await agents.ListCommissionsAsync(null, ct);
        var list = new List<AgentAgreementStats>();
        foreach (var agreement in await agreements.ListAsync(ct))
        {
            var who = await directory.FindAsync(agreement.AgentId, ct);
            var mandates = await agents.ListMandatesByAgentAsync(agreement.AgentId, ct);
            var own = commissions.Where(c => c.AgentId == agreement.AgentId).ToList();
            var due = agreement.PayoutDue(now);
            list.Add(new AgentAgreementStats(
                agreement,
                who?.Name ?? agreement.LegalName,
                who?.Organization ?? "",
                mandates.Count(m => m.StatusAt(now) == MandateStatus.Active),
                own.Count,
                own.Sum(c => c.Amount),
                own.Where(c => agreement.PayoutDue(c.AccruedAt) == due).Sum(c => c.Amount),
                due));
        }
        return list;
    }
}
