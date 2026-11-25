using AutonomyPolicy = AlfaVovremya.Domain.Autonomy.AutonomyPolicy;
using System.Text.Json;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Ai;
using AlfaVovremya.Application.DraftChecks;
using AlfaVovremya.Application.Recommendations;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Autonomy;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Application.Autonomy;

/// <summary>Выключатель и лимит: меняются настройкой, без пересборки (J18-R5).</summary>
public sealed class AutonomyOptions
{
    public const string Section = "Ai";

    /// <summary>0 — только ответы; 3 — действия после подтверждения человеком.</summary>
    public int MaxAutonomy { get; set; } = AutonomyPolicy.MaxImplemented;

    public int MaxActionsPerHour { get; set; } = 20;
}

public interface IAiActionRepository
{
    Task<AiAction?> FindAsync(Guid id, CancellationToken ct);
    Task<int> CountSinceAsync(string actorId, DateTimeOffset since, CancellationToken ct);
    Task<IReadOnlyList<AiAction>> ListAsync(int limit, CancellationToken ct);
    void Add(AiAction action);
    Task SaveChangesAsync(CancellationToken ct);
}

/// <summary>Число и откуда оно: агент видит источник каждого значения.</summary>
public sealed record ProposedValue(string Name, string Value, string Source);

public sealed record TermsProposal(Guid ActionId, ProductCode Product, decimal Amount, int TermMonths, string Purpose, IReadOnlyList<ProposedValue> Sources);

internal sealed record ProposedTerms(ProductCode Product, decimal Amount, int TermMonths, string Purpose);

/// <summary>
/// Автономия уровней 2–3 для агента (J18): предлагает условия и выполняет только после подтверждения — с правами агента, а не системы.
/// HTTP-методы — в кабинете агента (A5): ProposeAsync, ConfirmAsync, RejectAsync, RollBackAsync.
/// </summary>
public sealed class AgentAutopilot(
    IAiActionRepository actions,
    AgentMandateService mandates,
    AgentDraftService drafts,
    DraftCheckService checks,
    ProductRecommender recommender,
    ILlmClient llm,
    Microsoft.Extensions.Options.IOptionsMonitor<AutonomyOptions> options,
    TimeProvider clock)
{
    private const int MaxRequestLength = 500;

    /// <summary>Уровень 2: «нужно 2 млн на склад» → продукт, сумма, срок, источник каждого числа. Ничего не создаёт.</summary>
    public async Task<TermsProposal> ProposeAsync(AgentRef agent, string inn, string text, CancellationToken ct)
    {
        var level = AutonomyPolicy.Ensure(ActorRole.Agent, nameof(AiTool.ProposeTerms), options.CurrentValue.MaxAutonomy);
        await mandates.EnsureAsync(agent, inn, MandateRights.PrepareApplications, ct);
        await EnsureRateAsync(agent, ct);
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxRequestLength) throw new DomainException($"Опишите задачу — до {MaxRequestLength} символов");
        // Текст — только данные для разбора: выбрать другой инструмент или клиента он не может
        var result = await recommender.RecommendAsync(inn, new NeedRequest(text, null, null, null, null), ct);
        var best = result.Products.FirstOrDefault(p => p.Eligible && p.Offer is not null && ProductCatalog.Get(p.Product).Collateral != CollateralPolicy.Required) ?? throw new DomainException(result.NothingFits ?? "Под этот запрос продукта без залога нет: условия с залогом введите вручную");
        var product = ProductCatalog.Get(best.Product);
        var amount = Math.Clamp(result.Need.Amount ?? best.Offer!.Amount, product.MinAmount, product.MaxAmount);
        var term = Math.Clamp(result.Need.TermMonths ?? best.Offer!.TermMonths, product.MinTerm, product.MaxTerm);
        var terms = new ProposedTerms(best.Product, amount, term, product.Purposes[0]);
        var sources = new List<ProposedValue>
        {
            new("Продукт", best.Name, best.Why.Count > 0 ? best.Why[0] : "подбор по цели"),
            new("Сумма", $"{amount:N0} ₽", result.Need.Amount is not null ? "из запроса агента" : "из предварительного расчёта банка"),
            new("Срок", $"{term} мес.", result.Need.TermMonths is not null ? "из запроса агента" : "стандартный для продукта"),
        };
        var action = new AiAction(ActorRole.Agent, agent.Id, new Inn(inn).Value, text, nameof(AiTool.CreateDraft), level + 1, JsonSerializer.Serialize(terms),
            await llm.IsAvailableAsync(ct) ? llm.Model : "rules", clock.GetUtcNow());
        actions.Add(action);
        await actions.SaveChangesAsync(ct);
        return new(action.Id, terms.Product, amount, term, terms.Purpose, sources);
    }

    /// <summary>Уровень 3: агент подтвердил — создаём черновик из сохранённых условий. Присланное заново не принимаем.</summary>
    public async Task<LoanApplication> ConfirmAsync(AgentRef agent, Guid actionId, CancellationToken ct)
    {
        var action = await OwnAsync(agent, actionId, ct);
        AutonomyPolicy.Ensure(ActorRole.Agent, action.Tool, options.CurrentValue.MaxAutonomy);
        if (action.Tool != nameof(AiTool.CreateDraft)) throw new DomainException("ИИ не может выполнить это действие");
        var terms = JsonSerializer.Deserialize<ProposedTerms>(action.Input) ?? throw new DomainException("Предложение повреждено");
        // Права — агента: доступ к клиенту проверяет тот же сервис, что и ручное создание. Ключ не даст создать второй черновик
        var draft = await drafts.CreateAsync(agent, action.CompanyInn, new DraftTerms(terms.Product, terms.Amount, terms.TermMonths, terms.Purpose, false, false), $"ai-{action.Id:N}", ct);
        action.Confirm(agent.Actor, draft.Id, clock.GetUtcNow());
        await actions.SaveChangesAsync(ct);
        return draft;
    }

    public async Task RejectAsync(AgentRef agent, Guid actionId, CancellationToken ct)
    {
        (await OwnAsync(agent, actionId, ct)).Reject(agent.Actor, clock.GetUtcNow());
        await actions.SaveChangesAsync(ct);
    }

    /// <summary>Откат: удалить созданный черновик, пока он не отправлен.</summary>
    public async Task RollBackAsync(AgentRef agent, Guid actionId, CancellationToken ct)
    {
        var action = await OwnAsync(agent, actionId, ct);
        if (action.ResultId is not { } draft) throw new DomainException("Откатывать нечего");
        await drafts.DeleteAsync(agent, action.CompanyInn, draft, ct);
        action.RollBack(clock.GetUtcNow());
        await actions.SaveChangesAsync(ct);
    }

    /// <summary>Уровень 3: повторить проверки черновика.</summary>
    public async Task RetryChecksAsync(AgentRef agent, string inn, Guid draftId, CancellationToken ct)
    {
        var level = AutonomyPolicy.Ensure(ActorRole.Agent, nameof(AiTool.RetryChecks), options.CurrentValue.MaxAutonomy);
        await EnsureRateAsync(agent, ct);
        await checks.RetryAsync(agent, inn, draftId, ct);
        var action = new AiAction(ActorRole.Agent, agent.Id, new Inn(inn).Value, "Повторить проверки", nameof(AiTool.RetryChecks), level, "{}", "rules", clock.GetUtcNow());
        action.Confirm(agent.Actor, draftId, clock.GetUtcNow());
        actions.Add(action);
        await actions.SaveChangesAsync(ct);
    }

    public Task<IReadOnlyList<AiAction>> JournalAsync(CancellationToken ct) => actions.ListAsync(200, ct);

    private async Task<AiAction> OwnAsync(AgentRef agent, Guid id, CancellationToken ct) =>
        await actions.FindAsync(id, ct) is { } action && action.ActorId == agent.Id ? action : throw new NotFoundException("Предложение не найдено");

    private async Task EnsureRateAsync(AgentRef agent, CancellationToken ct)
    {
        if (await actions.CountSinceAsync(agent.Id, clock.GetUtcNow().AddHours(-1), ct) >= options.CurrentValue.MaxActionsPerHour)
            throw new DomainException("Лимит действий ИИ на час исчерпан");
    }
}
