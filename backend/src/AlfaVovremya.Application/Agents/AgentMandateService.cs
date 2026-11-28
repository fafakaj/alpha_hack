using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Application.Agents;

/// <summary>Доступ агента к клиенту: запрос агента, ответ клиента, проверка права на каждое действие.</summary>
public sealed class AgentMandateService(
    IAgentRepository agents,
    ILoanApplicationRepository applications,
    IBorrowerDataGateway gateway,
    TimeProvider clock,
    ILogger<AgentMandateService> log)
{
    /// <summary>
    /// Один ответ агенту и для ИНН вне реестра, и для компании, которая не обслуживается в банке: перебором ИНН
    /// нельзя узнать, кто клиент Альфы (P2). Настоящая причина — только в журнале банка.
    /// </summary>
    public const string RequestRefused = "Не удалось отправить запрос доступа. Проверьте ИНН или попросите клиента подключить вас в своём кабинете";

    // ---------- Агент ----------

    /// <summary>Запросить доступ. Открытый запрос или действующий доступ возвращается как есть — второй не создаётся.</summary>
    public async Task<AgentMandate> RequestAsync(AgentRef agent, string inn, MandateRights rights, int termDays, CancellationToken ct)
    {
        var company = new Inn(inn);
        var now = clock.GetUtcNow();
        var mandate = AgentMandate.Request(agent, company, rights, termDays, now);
        // Агентский канал — для действующих клиентов банка: привлечение новых в задачу не входит
        var reason = await gateway.FindRegistrationAsync(company.Value, ct) is null ? "not_in_registry"
            : !(await gateway.GetAccountProfileAsync(company.Value, ct)).HasStatements ? "not_a_bank_client"
            : null;
        if (reason is not null)
        {
            log.LogWarning("Agent {AgentId} mandate request refused for {Inn}: {Reason}", agent.Id, company.Value, reason);
            throw new NotFoundException(RequestRefused);
        }

        if (await agents.FindOpenMandateAsync(agent.Id, company.Value, ct) is { } open)
        {
            if (open.StatusAt(now) != MandateStatus.Expired) return open;
            // Сначала освобождаем место под новый запрос: уникальный индекс допускает один незакрытый доступ
            open.Expire(now);
            await agents.SaveChangesAsync(ct);
        }
        agents.AddMandate(mandate);
        await agents.SaveChangesAsync(ct);
        return mandate;
    }

    public async Task<AgentMandate> RequestRenewalAsync(AgentRef agent, Guid id, int days, CancellationToken ct)
    {
        var mandate = await agents.FindMandateAsync(id, ct);
        if (mandate is null || mandate.AgentId != agent.Id) throw new NotFoundException($"Доступ {id} не найден");
        mandate.RequestRenewal(days, clock.GetUtcNow());
        await agents.SaveChangesAsync(ct);
        return mandate;
    }

    public Task<AgentMandate> DecideRenewalAsync(string inn, Guid id, Guid renewalId, bool approve, string actor, CancellationToken ct) =>
        agents.WithRevocationLockAsync(id, new Inn(inn).Value, async () =>
        {
            var mandate = await OwnedAsync(inn, id, ct);
            mandate.DecideRenewal(renewalId, approve, actor, clock.GetUtcNow());
            await agents.SaveChangesAsync(ct);
            return mandate;
        }, ct);

    public Task<IReadOnlyList<AgentMandate>> ListByAgentAsync(AgentRef agent, CancellationToken ct) => agents.ListMandatesByAgentAsync(agent.Id, ct);

    /// <summary>
    /// Есть ли у агента право на этого клиента прямо сейчас. Нет доступа, он отозван, истёк или клиента не существует —
    /// одинаковый 404: по ответу не узнать, чей это клиент.
    /// </summary>
    public async Task EnsureAsync(AgentRef agent, string inn, MandateRights right, CancellationToken ct)
    {
        var mandate = await agents.FindOpenMandateAsync(agent.Id, new Inn(inn).Value, ct);
        if (mandate is null || !mandate.Allows(right, clock.GetUtcNow()))
            throw new NotFoundException($"Клиент с ИНН {inn} не найден среди ваших клиентов");
    }

    // ---------- Клиент ----------

    public Task<IReadOnlyList<AgentMandate>> ListByCompanyAsync(string inn, CancellationToken ct) =>
        agents.ListMandatesByCompanyAsync(new Inn(inn).Value, ct);

    public async Task<AgentMandate> ConfirmAsync(string inn, Guid id, string actor, CancellationToken ct, MandateRights? rights = null, int? days = null)
    {
        var mandate = await OwnedAsync(inn, id, ct);
        mandate.Confirm(actor, clock.GetUtcNow(), rights, days);
        await agents.SaveChangesAsync(ct);
        return mandate;
    }

    public Task<AgentMandate> ChangeTermsAsync(string inn, Guid id, MandateRights rights, int? days, string actor, CancellationToken ct) =>
        agents.WithRevocationLockAsync(id, new Inn(inn).Value, async () =>
        {
            var mandate = await OwnedAsync(inn, id, ct);
            mandate.ChangeTerms(rights, days, actor, clock.GetUtcNow());
            await agents.SaveChangesAsync(ct);
            return mandate;
        }, ct);

    /// <summary>Отклонить запрос или отозвать доступ. Неподтверждённые заявки этого агента закрываются вместе с доступом.</summary>
    public Task<AgentMandate> RevokeAsync(string inn, Guid id, string actor, CancellationToken ct)
    {
        var company = new Inn(inn).Value;
        return agents.WithRevocationLockAsync(id, company, () => RevokeLockedAsync(company, id, actor, ct), ct);
    }

    private async Task<AgentMandate> RevokeLockedAsync(string inn, Guid id, string actor, CancellationToken ct)
    {
        var mandate = await OwnedAsync(inn, id, ct);
        var now = clock.GetUtcNow();
        mandate.Revoke(actor, now);
        var unsent = (await applications.ListByCompanyAsync(mandate.CompanyInn, ct))
            .Where(a => a.AgentId == mandate.AgentId && StatusTransitions.NotSent.Contains(a.Status));
        foreach (var draft in unsent) draft.CloseUnsent(actor, "Клиент отозвал доступ агента", now);
        await agents.SaveChangesAsync(ct);
        return mandate;
    }

    /// <summary>Чужой доступ неотличим от несуществующего (404).</summary>
    private async Task<AgentMandate> OwnedAsync(string inn, Guid id, CancellationToken ct)
    {
        var mandate = await agents.FindMandateAsync(id, ct);
        return mandate is not null && mandate.CompanyInn == new Inn(inn).Value ? mandate : throw new NotFoundException($"Доступ {id} не найден");
    }
}
