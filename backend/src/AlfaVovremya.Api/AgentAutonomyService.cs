using AlfaVovremya.Application;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Ai;
using AlfaVovremya.Application.Notifications;
using AlfaVovremya.Application.Recommendations;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using AiAction = AlfaVovremya.Domain.Autonomy.AiAction;
using AiActionStatus = AlfaVovremya.Domain.Autonomy.AiActionStatus;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AlfaVovremya.Api;

internal sealed record ProposalInput(ProductCode Product, decimal Amount, int TermMonths, string Purpose,
    string? Explanation = null, Guid? ApplicationId = null, int? Revision = null)
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    internal static ProposalInput Read(AiAction action) => JsonSerializer.Deserialize<ProposalInput>(action.Input, Json)
        ?? throw new DomainException("Не удалось прочитать сохранённые условия");
}

public sealed class AgentAutonomyService(AppDbContext db, AgentMandateService mandates, AgentDraftService drafts,
    ProductRecommender recommender, IDraftCheckStore checks, ILlmClient llm, IConfiguration configuration, TimeProvider clock)
{
    public async Task<AiAction> ProposeDraftAsync(AgentRef actor, string inn, string? text, CancellationToken ct)
    {
        Require(AutonomyPolicy.CreateDraft, 2);
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length > NeedParser.MaxTextLength)
            throw new DomainException($"Опишите цель и сумму в пределах {NeedParser.MaxTextLength} символов");
        text = text.Trim();
        await mandates.EnsureAsync(actor, inn, MandateRights.PrepareApplications, ct);
        var numbers = NeedParser.ParseWithRules(text);
        if (numbers.Amount is not { } amount) throw new DomainException("Укажите в запросе сумму в рублях");
        var result = await recommender.RecommendAsync(inn, new NeedRequest(text, null, amount, numbers.TermMonths, null), ct);
        var choice = result.Products.FirstOrDefault(p => p.Eligible && ProductCatalog.Get(p.Product).Collateral != CollateralPolicy.Required);
        if (choice is null) throw new DomainException("Для этой потребности нет подходящего предложения без ввода данных о залоге");
        var product = ProductCatalog.Get(choice.Product);
        // Срок контроферты — тоже условия банка, которых агент не видит (P1): берём срок только из одобрения
        var approvedTerm = choice.Outcome == AlfaVovremya.Domain.Scoring.Outcome.Approved ? choice.Offer?.TermMonths : null;
        var term = numbers.TermMonths ?? approvedTerm ?? product.MinTerm;
        product.EnsureTermsAllowed(amount, term);
        var purpose = result.Need.Purpose is { } parsed ? NeedParser.Title(parsed) : text[..Math.Min(200, text.Length)];
        var termSource = numbers.TermMonths.HasValue ? "из запроса агента" :
            approvedTerm is not null ? "из предварительного расчёта по продукту" : "минимальный срок по каталогу";
        var explanation = $"Сумма {amount:N0} ₽ из запроса агента. Срок {term} мес. {termSource}. " +
            $"«{product.Name}» выбран подбором банка по цели и доступным условиям. Решение принимает банк.";
        Require(AutonomyPolicy.CreateDraft, 2);
        await mandates.EnsureAsync(actor, inn, MandateRights.PrepareApplications, ct);
        return await SaveProposalAsync(actor, inn, AutonomyPolicy.CreateDraft, text,
            result.Need.Source == "llm" ? llm.Model ?? "llm" : "rules",
            new(product.Code, amount, term, purpose, explanation), ct);
    }

    public async Task<AiAction> ProposeAssistanceAsync(AgentRef actor, string inn, Guid applicationId,
        string? tool, CancellationToken ct)
    {
        if (tool is not (AutonomyPolicy.RetryChecks or AutonomyPolicy.RequestDocument))
            throw new DomainException("Действие с заявкой недоступно");
        Require(tool, 2);
        var app = await drafts.GetAsync(actor, inn, applicationId, ct, MandateRights.PrepareApplications);
        var explanation = await AssistanceTextAsync(tool, app, ct);
        return await SaveProposalAsync(actor, inn, tool,
            tool == AutonomyPolicy.RetryChecks ? "Повторить проверки" : "Запросить документ по запросу банка",
            "rules", new(app.Product, app.Amount, app.TermMonths, app.Purpose, explanation, app.Id, app.DraftRevision), ct);
    }

    public async Task<List<AiAction>> ListAsync(AgentRef actor, string inn, CancellationToken ct)
    {
        await mandates.EnsureAsync(actor, inn, MandateRights.PrepareApplications, ct);
        return await db.AiActions.AsNoTracking().Where(a => a.Role == ActorRole.Agent && a.ActorId == actor.Id && a.CompanyInn == inn)
            .OrderByDescending(a => a.At).ThenByDescending(a => a.Id).Take(50).ToListAsync(ct);
    }

    public async Task<LoanApplication> ConfirmAsync(AgentRef actor, string inn, Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var action = await LockedActionAsync(actor, inn, id, ct);
        var tool = PublicTool(action.Tool);
        Require(tool, 3);
        if (action.Status == AiActionStatus.Confirmed && action.ResultId is { } previousId)
            return await drafts.GetAsync(actor, inn, previousId, ct, MandateRights.PrepareApplications);
        if (action.Status != AiActionStatus.Proposed) throw new DomainException("Предложение уже закрыто");
        var input = ProposalInput.Read(action);

        var now = clock.GetUtcNow();
        var since = now.AddHours(-1);
        var limit = configuration.GetValue<int?>("Ai:ActionsPerAgentPerHour") ?? configuration.GetValue("Ai:MaxActionsPerHour", 20);
        if (await db.AiActions.CountAsync(a => a.Role == ActorRole.Agent && a.ActorId == actor.Id && a.ConfirmedAt > since, ct) >= limit)
            throw new AiActionLimitException();

        LoanApplication app;
        if (tool == AutonomyPolicy.CreateDraft)
        {
            var terms = new DraftTerms(input.Product, input.Amount, input.TermMonths, input.Purpose, false, false);
            app = await drafts.CreateAsync(actor, inn, terms, $"ai-{id:N}", ct);
        }
        else
        {
            app = await LockedApplicationAsync(actor, inn, input.ApplicationId ?? throw new DomainException("В предложении отсутствует заявка"), ct);
            if (app.DraftRevision != input.Revision)
                throw new StaleVersionException("Редакция заявки изменилась. Подготовьте новое предложение");
            var explanation = await AssistanceTextAsync(tool, app, ct);
            if (explanation != input.Explanation)
                throw new StaleVersionException("Запрос банка изменился. Подготовьте новое предложение");
            if (tool == AutonomyPolicy.RetryChecks)
            {
                await checks.RetryAsync(app, ct);
            }
            else if (tool == AutonomyPolicy.RequestDocument)
            {
                db.Notifications.Add(new Notification(RecipientRole.Client, inn, "Агент напоминает о документе",
                    $"{actor.Name}. {explanation}", now, app.Id));
            }
            else throw new DomainException("Действие недоступно");
        }

        action.Confirm(actor.Id, app.Id, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return app;
    }

    public async Task<LoanApplication> UndoAsync(AgentRef actor, string inn, Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var action = await LockedActionAsync(actor, inn, id, ct);
        if (PublicTool(action.Tool) != AutonomyPolicy.CreateDraft || action.ResultId is not { } appId || action.ConfirmedAt is null)
            throw new DomainException("Отменить можно только создание подтверждённого черновика");
        var app = await LockedApplicationAsync(actor, inn, appId, ct);
        if (action.UndoneAt.HasValue) return app;
        if (app.Status != ApplicationStatus.Draft || app.History.Any(h => h.To == ApplicationStatus.AwaitingClient))
            throw new DomainException("Отмена доступна до первой отправки клиенту");
        app = await drafts.DeleteAsync(actor, inn, app.Id, ct);
        action.RollBack(clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return app;
    }

    private void Require(string tool, int level) =>
        AutonomyPolicy.Require(AgentAuth.Role, tool, level, configuration.GetValue("Ai:MaxAutonomy", 3));

    internal static string PublicTool(string tool) => tool switch
    {
        nameof(Domain.Autonomy.AiTool.CreateDraft) => AutonomyPolicy.CreateDraft,
        nameof(Domain.Autonomy.AiTool.RetryChecks) => AutonomyPolicy.RetryChecks,
        _ => tool,
    };

    public async Task<AiAction> RejectAsync(AgentRef actor, string inn, Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var action = await LockedActionAsync(actor, inn, id, ct);
        if (action.Status != AiActionStatus.Rejected)
        {
            action.Reject(actor.Id, clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return action;
    }

    private async Task<AiAction> SaveProposalAsync(AgentRef actor, string inn, string tool, string request,
        string model, ProposalInput input, CancellationToken ct)
    {
        var action = new AiAction(ActorRole.Agent, actor.Id, inn, request, tool, 2,
            JsonSerializer.Serialize(input, ProposalInput.Json), model, clock.GetUtcNow());
        db.AiActions.Add(action);
        await db.SaveChangesAsync(ct);
        return action;
    }

    private async Task<AiAction> LockedActionAsync(AgentRef actor, string inn, Guid id, CancellationToken ct)
    {
        // Между экземплярами API все подтверждения одного агента делят один часовой лимит.
        var key = $"ai-actions:{actor.Id}";
        if (!db.Database.IsSqlite())
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
            await db.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM agent_mandates WHERE "AgentId" = {actor.Id} AND "CompanyInn" = {inn}
                AND "Status" = 'Active' FOR SHARE
                """, ct);
        }
        await mandates.EnsureAsync(actor, inn, MandateRights.PrepareApplications, ct);
        return await db.AiActions.FirstOrDefaultAsync(a => a.Id == id && a.Role == ActorRole.Agent && a.ActorId == actor.Id && a.CompanyInn == inn, ct)
            ?? throw new NotFoundException("Предложение не найдено");
    }

    private async Task<LoanApplication> LockedApplicationAsync(AgentRef actor, string inn, Guid id, CancellationToken ct)
    {
        if (!db.Database.IsSqlite()) await db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM loan_applications WHERE "Id" = {id} AND "AgentId" = {actor.Id} AND "CompanyInn" = {inn} FOR UPDATE
            """, ct);
        return await drafts.GetAsync(actor, inn, id, ct, MandateRights.PrepareApplications);
    }

    private async Task<string> AssistanceTextAsync(string tool, LoanApplication app, CancellationToken ct)
    {
        if (tool == AutonomyPolicy.RequestDocument && app.InfoRequest is { } request)
            return $"Банк запросил документ: {request.What}";
        if (tool == AutonomyPolicy.RetryChecks && app.Status == ApplicationStatus.Draft)
        {
            var list = await checks.ReadAsync(app, ct);
            if (list.Items.Any(c => c.Status is CheckStatus.Failed or CheckStatus.Blocked or CheckStatus.Warning))
                return $"Повторить проверки с замечаниями для редакции {app.DraftRevision}";
        }
        throw new DomainException("На текущем этапе это действие по заявке недоступно");
    }
}
