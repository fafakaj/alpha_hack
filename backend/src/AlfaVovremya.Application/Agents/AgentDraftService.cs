using AlfaVovremya.Application.Applications;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Agents;

/// <summary>
/// Заявки глазами агента. Каждый метод сам проверяет действующий доступ к клиенту, поэтому HTTP-методам агента (A5)
/// остаётся передать сюда агента из токена. Подтвердить заявку, принять оферту и подписать агент не может: таких методов нет.
/// </summary>
public sealed class AgentDraftService(
    ILoanApplicationRepository applications,
    AgentMandateService mandates,
    LoanApplicationService loans,
    IAgentRepository agents,
    TimeProvider clock,
    IDraftCheckStore checks,
    Offers.OfferService? offers = null)
{
    private const int MaxKeyLength = 50;

    public Task<LoanApplication> CreateAsync(AgentRef agent, string inn, DraftTerms terms, string? idempotencyKey, CancellationToken ct)
    {
        var company = new Inn(inn);
        return agents.WithCreationLockAsync(agent.Id, company.Value, () => CreateUnderMandateAsync(agent, company, terms, idempotencyKey, ct), ct);
    }

    private async Task<LoanApplication> CreateUnderMandateAsync(AgentRef agent, Inn company, DraftTerms terms, string? idempotencyKey, CancellationToken ct)
    {
        await mandates.EnsureAsync(agent, company.Value, MandateRights.PrepareApplications, ct);
        Domain.Products.ProductCatalog.Get(terms.Product).EnsureTermsAllowed(terms.Amount, terms.TermMonths);
        if (idempotencyKey is { Length: > MaxKeyLength }) throw new DomainException($"Idempotency-Key — до {MaxKeyLength} символов");
        // Ключи агентов и клиента не пересекаются
        var key = idempotencyKey is null ? null : $"{agent.Id}:{idempotencyKey}";
        LoanApplication OwnReplay(LoanApplication saved) =>
            saved.AgentId == agent.Id && saved.Channel == ApplicationChannel.Agent ? saved
                : throw new DuplicateRequestException();
        if (key is not null && await applications.FindByIdempotencyKeyAsync(company.Value, key, ct) is { } existing)
            return OwnReplay(existing);
        if (terms.OfferId is { } id)
        {
            var offer = offers is null ? null : await offers.FindAssignedAsync(agent, company.Value, id, ct);
            var now = clock.GetUtcNow();
            if (offer is null)
                throw new NotFoundException("Предложение не найдено");
            if (offer.Product != terms.Product || offer.Amount != terms.Amount || offer.TermMonths != terms.TermMonths || offer.Collateral != terms.Collateral)
                throw new DomainException("Для черновика по предложению выберите предложенные условия");
            if (offer.CollateralType is { } type && offer.CollateralValue is { } value)
            {
                var pledge = Domain.Products.Pledge.Create(type, value);
                if (terms.Pledge is not null && terms.Pledge != pledge)
                    throw new DomainException("Вид и стоимость залога должны совпадать с предложением банка");
                terms = terms with { Pledge = pledge };
            }
            offer.View(now);
        }
        var draft = LoanApplication.CreateDraft(company, agent, terms, key, clock.GetUtcNow());
        applications.Add(draft);
        try
        {
            await applications.SaveChangesAsync(ct);
        }
        catch (DuplicateRequestException) when (key is not null)
        {
            // Двойной клик: параллельный запрос с тем же ключом сохранил черновик раньше
            return OwnReplay(await applications.FindByIdempotencyKeyAsync(company.Value, key, ct) ?? throw new DomainException("Повторите запрос"));
        }
        return draft;
    }

    public Task<LoanApplication> UpdateAsync(AgentRef agent, string inn, Guid id, DraftTerms terms, CancellationToken ct, int? expectedRevision = null) =>
        MutateAsync(agent, inn, id, a =>
        {
            if (expectedRevision.HasValue && expectedRevision != a.DraftRevision)
                throw new StaleVersionException("Черновик изменился. Сверьте условия с текущей редакцией.");
            a.UpdateDraft(agent, terms, clock.GetUtcNow());
        }, ct);

    public Task<LoanApplication> SendAsync(AgentRef agent, string inn, Guid id, CancellationToken ct,
        bool acknowledgeWarnings = false, ViewedDraftChecks? viewed = null) => agents.WithCreationLockAsync(agent.Id, inn, async () =>
    {
        var draft = await GetAsync(agent, inn, id, ct, MandateRights.PrepareApplications);
        if (viewed is not null && viewed.Revision != draft.DraftRevision)
            throw new StaleVersionException("Условия черновика изменились. Проверьте текущую редакцию перед отправкой");
        var results = await checks.PrepareSendAsync(draft, ct);
        if (results.Items.Any(c => c.Status is CheckStatus.Queued or CheckStatus.Running))
            throw new DraftChecksPendingException();
        if (viewed is not null && !string.Equals(viewed.Token, results.Token, StringComparison.Ordinal))
            throw new StaleVersionException("Результаты проверок изменились. Ознакомьтесь с ними ещё раз");
        var acknowledgement = DraftCheckPolicy.Validate(results, acknowledgeWarnings);
        draft.SendToClient(agent, clock.GetUtcNow(), acknowledgement);
        await applications.SaveChangesAsync(ct);
        return draft;
    }, ct);

    public Task<LoanApplication> SetContactAsync(AgentRef agent, string inn, Guid id, ContactAgreement? agreement, DateTimeOffset expectedUpdate, CancellationToken ct) =>
        MutateAsync(agent, inn, id, a => a.SetContact(agent, agreement, expectedUpdate, clock.GetUtcNow()), ct);

    public Task<LoanApplication> DeleteAsync(AgentRef agent, string inn, Guid id, CancellationToken ct) =>
        MutateAsync(agent, inn, id, a => a.DeleteDraft(agent, clock.GetUtcNow()), ct);

    /// <summary>Документ по запросу банка. Скачать документы клиента агент не может.</summary>
    public Task<LoanApplication> UploadDocumentAsync(AgentRef agent, string inn, Guid id, UploadedFile file, CancellationToken ct) =>
        agents.WithCreationLockAsync(agent.Id, inn, async () =>
    {
        var application = await GetAsync(agent, inn, id, ct, MandateRights.UploadDocuments);
        if (application.Status is not (ApplicationStatus.Draft or ApplicationStatus.NeedInfo))
            throw new DomainException("Банк сейчас не запрашивает документы по этой заявке");
        return await loans.UploadDocumentAsync(id, file, Author.Of(agent), ct);
    }, ct);

    public async Task<LoanApplication> GetAsync(AgentRef agent, string inn, Guid id, CancellationToken ct, MandateRights right = MandateRights.ViewApplications)
    {
        await mandates.EnsureAsync(agent, inn, right, ct);
        var application = await applications.FindAsync(id, ct);
        // Заявки самого клиента и других агентов этому агенту не видны
        return application is not null && application.AgentId == agent.Id && application.CompanyInn == new Inn(inn).Value
            ? application
            : throw new NotFoundException($"Заявка {id} не найдена");
    }

    /// <summary>Свои заявки — только по клиентам с действующим доступом.</summary>
    public async Task<IReadOnlyList<LoanApplication>> ListAsync(AgentRef agent, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var clients = (await agents.ListMandatesByAgentAsync(agent.Id, ct))
            .Where(m => m.Allows(MandateRights.ViewApplications, now))
            .Select(m => m.CompanyInn)
            .ToHashSet();
        return (await applications.ListByAgentAsync(agent.Id, ct)).Where(a => clients.Contains(a.CompanyInn)).ToList();
    }

    /// <summary>Что требует действий агента сейчас: самые давние — первыми.</summary>
    public async Task<IReadOnlyList<(LoanApplication Application, NextStep Step)>> TasksAsync(AgentRef agent, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return (await ListAsync(agent, ct))
            .Select(a =>
            {
                var step = NextSteps.For(a, ActorRole.Agent, now);
                if (!step.Yours && !a.IsStalled && !a.OfferExpired(now) && a.PendingDecision is null
                    && a.CurrentContact()?.Contact?.ForAgent(now) is { Yours: true } check)
                    step = check;
                return (Application: a, Step: step);
            })
            .Where(t => t.Step.Yours)
            .OrderBy(t => t.Application.UpdatedAt)
            .ToList();
    }

    public Task<IReadOnlyList<AgentCommission>> CommissionsAsync(AgentRef agent, CancellationToken ct) => agents.ListCommissionsAsync(agent.Id, ct);

    private Task<LoanApplication> MutateAsync(AgentRef agent, string inn, Guid id, Action<LoanApplication> action, CancellationToken ct) =>
        agents.WithCreationLockAsync(agent.Id, inn, async () =>
    {
        var application = await GetAsync(agent, inn, id, ct, MandateRights.PrepareApplications);
        action(application);
        await applications.SaveChangesAsync(ct);
        return application;
    }, ct);

}
