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

namespace AlfaVovremya.Api;

public sealed class AgentAutonomyService(AppDbContext db, AgentMandateService mandates, AgentDraftService drafts,
    ProductRecommender recommender, IDraftCheckStore checks, ILlmClient llm, IConfiguration configuration, TimeProvider clock)
{
    public async Task<AgentAiAction> ProposeDraftAsync(AgentRef actor, string inn, string? text, CancellationToken ct)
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
        var term = numbers.TermMonths ?? choice.Offer?.TermMonths ?? product.MinTerm;
        product.EnsureTermsAllowed(amount, term);
        var purpose = result.Need.Purpose is { } parsed ? NeedParser.Title(parsed) : text[..Math.Min(200, text.Length)];
        var termSource = numbers.TermMonths.HasValue ? "из запроса агента" :
            choice.Offer is not null ? "из предварительного расчёта по продукту" : "минимальный срок по каталогу";
        var explanation = $"Сумма {amount:N0} ₽ из запроса агента. Срок {term} мес. {termSource}. " +
            $"«{product.Name}» выбран подбором банка по цели и доступным условиям. Решение принимает банк.";
        Require(AutonomyPolicy.CreateDraft, 2);
        await mandates.EnsureAsync(actor, inn, MandateRights.PrepareApplications, ct);
        return await SaveProposalAsync(new AgentAiAction
        {
            Id = Guid.CreateVersion7(clock.GetUtcNow()), AgentId = actor.Id, CompanyInn = inn,
            Tool = AutonomyPolicy.CreateDraft, Request = text,
            ModelVersion = result.Need.Source == "llm" ? llm.Model ?? "llm" : "rules",
            Explanation = explanation, Product = product.Code, Amount = amount, TermMonths = term, Purpose = purpose,
            ProposedAt = clock.GetUtcNow(),
        }, ct);
    }

    public async Task<AgentAiAction> ProposeAssistanceAsync(AgentRef actor, string inn, Guid applicationId,
        string? tool, CancellationToken ct)
    {
        if (tool is not (AutonomyPolicy.RetryChecks or AutonomyPolicy.RequestDocument))
            throw new DomainException("Действие с заявкой недоступно");
        Require(tool, 2);
        var app = await drafts.GetAsync(actor, inn, applicationId, ct, MandateRights.PrepareApplications);
        var explanation = await AssistanceTextAsync(tool, app, ct);
        return await SaveProposalAsync(new AgentAiAction
        {
            Id = Guid.CreateVersion7(clock.GetUtcNow()), AgentId = actor.Id, CompanyInn = inn, Tool = tool,
            Request = tool == AutonomyPolicy.RetryChecks ? "Повторить проверки" : "Запросить документ по запросу банка",
            ModelVersion = "rules", Explanation = explanation, ApplicationId = app.Id, Revision = app.DraftRevision,
            Product = app.Product, Amount = app.Amount, TermMonths = app.TermMonths, Purpose = app.Purpose,
            ProposedAt = clock.GetUtcNow(),
        }, ct);
    }

    public async Task<List<AgentAiAction>> ListAsync(AgentRef actor, string inn, CancellationToken ct)
    {
        await mandates.EnsureAsync(actor, inn, MandateRights.PrepareApplications, ct);
        return await db.AiActions.AsNoTracking().Where(a => a.AgentId == actor.Id && a.CompanyInn == inn)
            .OrderByDescending(a => a.ProposedAt).ThenByDescending(a => a.Id).Take(50).ToListAsync(ct);
    }

    public async Task<LoanApplication> ConfirmAsync(AgentRef actor, string inn, Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var action = await LockedActionAsync(actor, inn, id, ct);
        Require(action.Tool, 3);
        if (action.UndoneAt.HasValue) throw new DomainException("Агент уже отменил это действие");
        if (action.ConfirmedAt.HasValue)
            return await drafts.GetAsync(actor, inn, action.ApplicationId!.Value, ct, MandateRights.PrepareApplications);

        var now = clock.GetUtcNow();
        var since = now.AddHours(-1);
        var limit = configuration.GetValue("Ai:ActionsPerAgentPerHour", 20);
        if (await db.AiActions.CountAsync(a => a.AgentId == actor.Id && a.ConfirmedAt > since, ct) >= limit)
            throw new AiActionLimitException();

        LoanApplication app;
        if (action.Tool == AutonomyPolicy.CreateDraft)
        {
            var terms = new DraftTerms(action.Product, action.Amount, action.TermMonths, action.Purpose, false, false);
            app = await drafts.CreateAsync(actor, inn, terms, $"ai-{id:N}", ct);
            action.ApplicationId = app.Id;
            action.Result = "Создан черновик";
        }
        else
        {
            app = await LockedApplicationAsync(actor, inn, action.ApplicationId!.Value, ct);
            if (app.DraftRevision != action.Revision)
                throw new StaleVersionException("Редакция заявки изменилась. Подготовьте новое предложение");
            var explanation = await AssistanceTextAsync(action.Tool, app, ct);
            if (explanation != action.Explanation)
                throw new StaleVersionException("Запрос банка изменился. Подготовьте новое предложение");
            if (action.Tool == AutonomyPolicy.RetryChecks)
            {
                await checks.RetryAsync(app, ct);
                action.Result = "Повторные проверки поставлены в очередь";
            }
            else if (action.Tool == AutonomyPolicy.RequestDocument)
            {
                db.Notifications.Add(new Notification(RecipientRole.Client, inn, "Агент напоминает о документе",
                    $"{actor.Name}. {explanation}", now, app.Id));
                action.Result = "Клиенту отправлено уведомление о запрошенном документе";
            }
            else throw new DomainException("Действие недоступно");
        }

        action.Level = 3;
        action.ConfirmedBy = actor.Id;
        action.ConfirmedAt = now;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return app;
    }

    public async Task<LoanApplication> UndoAsync(AgentRef actor, string inn, Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var action = await LockedActionAsync(actor, inn, id, ct);
        if (action.Tool != AutonomyPolicy.CreateDraft || action.ApplicationId is not { } appId || action.ConfirmedAt is null)
            throw new DomainException("Отменить можно только создание подтверждённого черновика");
        var app = await LockedApplicationAsync(actor, inn, appId, ct);
        if (action.UndoneAt.HasValue) return app;
        if (app.Status != ApplicationStatus.Draft || app.History.Any(h => h.To == ApplicationStatus.AwaitingClient))
            throw new DomainException("Отмена доступна до первой отправки клиенту");
        app = await drafts.DeleteAsync(actor, inn, app.Id, ct);
        action.UndoneAt = clock.GetUtcNow();
        action.Result = "Созданный черновик отменён агентом";
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return app;
    }

    private void Require(string tool, int level) =>
        AutonomyPolicy.Require(AgentAuth.Role, tool, level, configuration.GetValue("Ai:MaxAutonomy", 3));

    private async Task<AgentAiAction> SaveProposalAsync(AgentAiAction action, CancellationToken ct)
    {
        db.AiActions.Add(action);
        await db.SaveChangesAsync(ct);
        return action;
    }

    private async Task<AgentAiAction> LockedActionAsync(AgentRef actor, string inn, Guid id, CancellationToken ct)
    {
        // Между экземплярами API все подтверждения одного агента делят один часовой лимит.
        var key = $"ai-actions:{actor.Id}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
        // Отзыв доступа и операция агента сериализуются до фиксации результата.
        await db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM agent_mandates WHERE "AgentId" = {actor.Id} AND "CompanyInn" = {inn}
            AND "Status" = 'Active' FOR SHARE
            """, ct);
        await mandates.EnsureAsync(actor, inn, MandateRights.PrepareApplications, ct);
        return await db.AiActions.FirstOrDefaultAsync(a => a.Id == id && a.AgentId == actor.Id && a.CompanyInn == inn, ct)
            ?? throw new NotFoundException("Предложение не найдено");
    }

    private async Task<LoanApplication> LockedApplicationAsync(AgentRef actor, string inn, Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"""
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
