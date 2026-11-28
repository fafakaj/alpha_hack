using AlfaVovremya.Application;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Ai;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Lending;
using AlfaVovremya.Application.Notifications;
using AlfaVovremya.Application.Offers;
using AlfaVovremya.Application.Recommendations;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Scoring;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

namespace AlfaVovremya.Api;

public static class AgentEndpoints
{
    public static void MapAgentApi(this RouteGroupBuilder api)
    {
        api.MapPost("/agent/login", AgentAuth.Login)
            .WithTags("Агент").AllowAnonymous().WithLoginLimit()
            .Produces<AccessTokenResponse>().Problems(400, 401, 429).WithSummary("Вход в кабинет агента");

        var agent = api.MapGroup("/agent").WithTags("Агент").RequireAuthorization(AgentAuth.Policy)
            .RequireRateLimiting("reads").AddEndpointFilter(AgentAuth.RequireActive).Problems(401, 403, 404, 409, 422, 429);

        agent.MapGet("/me", (HttpContext http) =>
        {
            var actor = AgentAuth.Current(http);
            return new AgentIdentityDto(actor.Id, actor.Name, actor.Organization);
        }).WithSummary("Профиль агента");

        agent.MapGet("/applications", async (HttpContext http, AgentDraftService drafts, CancellationToken ct) =>
            (await drafts.ListAsync(AgentAuth.Current(http), ct)).Select(ApplicationDto.ForAgent))
            .WithSummary("Свои заявки по действующим доступам");

        agent.MapGet("/tasks", async (HttpContext http, AgentDraftService drafts, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            var tasks = await drafts.TasksAsync(AgentAuth.Current(http), ct);
            return tasks.OrderBy(t => Priority(t.Step.Action)).ThenBy(t => t.Application.UpdatedAt)
                .Select(t => new AgentTaskDto(ApplicationDto.ForAgent(t.Application), t.Step,
                    (long)Math.Max(0, (now - t.Application.UpdatedAt).TotalMinutes)));
        }).WithSummary("Задачи агента по срочности");

        agent.MapGet("/clients", async (HttpContext http, AgentMandateService mandates, IBorrowerDataGateway gateway, IMemoryCache cache, TimeProvider clock, CancellationToken ct) =>
        {
            var now = clock.GetUtcNow();
            var list = await mandates.ListByAgentAsync(AgentAuth.Current(http), ct);
            // Название видно там же, где карточка клиента: доступ действует и даёт просмотр заявок
            return await Task.WhenAll(list.Select(async m =>
            {
                var dto = MandateDto.From(m, now);
                var names = dto.Status == MandateStatus.Active && dto.Rights.Contains(MandateRights.ViewApplications)
                    ? await NameAsync(gateway, cache, m.CompanyInn, ct) : null;
                return AgentMandateRow.From(m, now, names?.Full, names?.Short);
            }));
        })
            .WithSummary("Клиенты и состояние доступа");

        agent.MapPost("/mandates/{id:guid}/renewals", async (Guid id, RenewalRequest r, HttpContext http,
            AgentMandateService mandates, TimeProvider clock, CancellationToken ct) =>
                AgentMandateRow.From(await mandates.RequestRenewalAsync(AgentAuth.Current(http), id, r.Days, ct), clock.GetUtcNow()))
            .Problems(404, 409, 422).WithSummary("Запросить продление действующего доступа");
        agent.MapPost("/mandates", async (AgentMandateRequest r, HttpContext http, AgentMandateService mandates, TimeProvider clock, CancellationToken ct) =>
        {
            var rights = r.Rights?.Aggregate(MandateRights.None, (selected, right) => selected | right) ?? MandateRights.All;
            var mandate = await mandates.RequestAsync(AgentAuth.Current(http), r.Inn, rights, r.TermDays, ct);
            return AgentMandateRow.From(mandate, clock.GetUtcNow());
        }).RequireRateLimiting("mandates").Problems(404, 429)
            .WithSummary("Запросить доступ у действующего клиента банка")
            .WithDescription("ИНН вне реестра и компания, которая не обслуживается в банке, дают один и тот же 404: перебором не узнать, кто клиент банка.");

        agent.MapGet("/commissions", async (HttpContext http, AgentDraftService drafts, AgentAgreementService agreements, CancellationToken ct) =>
        {
            var me = AgentAuth.Current(http);
            var agreement = await agreements.ForAgentAsync(me.Id, ct);
            return (await drafts.CommissionsAsync(me, ct))
                .Select(c => new AgentCommissionDto(c.Id, c.ApplicationId, c.Amount, c.BaseAmount, c.Rate, c.AccruedAt, c.TrancheNo,
                    agreement?.PayoutDue(c.AccruedAt)));
        })
            .WithSummary("Начисленные вознаграждения агента и срок выплаты по акту за месяц начисления");

        agent.MapGet("/agreement", async (HttpContext http, AgentAgreementService agreements, CancellationToken ct) =>
                AgentAgreementDto.From(await agreements.ForAgentAsync(AgentAuth.Current(http).Id, ct)
                    ?? throw new NotFoundException("Агентский договор с банком не найден. Обратитесь к куратору программы")))
            .WithSummary("Агентский договор с банком: сторона, налоговый режим, ставка, потолок и день выплаты");

        agent.MapGet("/notifications", async (HttpContext http, bool? unread, NotificationService notes, CancellationToken ct) =>
            NotificationsDto.From(await notes.ListAsync(Recipient.Agent(AgentAuth.Current(http).Id), unread == true, ct)))
            .WithSummary("Уведомления агента");
        agent.MapPost("/notifications/{id:guid}/read", async (HttpContext http, Guid id, NotificationService notes, CancellationToken ct) =>
        {
            await notes.MarkReadAsync(Recipient.Agent(AgentAuth.Current(http).Id), id, ct);
            return Results.NoContent();
        }).Produces(204).WithSummary("Прочитать уведомление");
        agent.MapPost("/notifications/read", async (HttpContext http, NotificationService notes, CancellationToken ct) =>
        {
            await notes.MarkAllReadAsync(Recipient.Agent(AgentAuth.Current(http).Id), ct);
            return Results.NoContent();
        }).Produces(204).WithSummary("Прочитать все уведомления");

        agent.MapGet("/offers", async (HttpContext http, OfferService offers, CancellationToken ct) =>
            (await offers.ListForAgentAsync(AgentAuth.Current(http), ct)).Select(o => new AgentBankOfferDto(o)))
            .WithSummary("Действующие предложения банка, порученные этому агенту");

        var client = agent.MapGroup("/clients/{inn}");
        client.MapPost("/tranche-advice", async (string inn, TrancheAdviceRequest r, HttpContext http,
            AgentMandateService mandates, TimeProvider clock, CancellationToken ct) =>
        {
            await mandates.EnsureAsync(AgentAuth.Current(http), inn, MandateRights.PrepareApplications, ct);
            return r.Calculate(clock);
        }).Produces<TrancheAdviceResult>().Produces(204).WithSummary("Рассчитать и объяснить клиенту план траншей");
        client.MapPost("/tranche-advice/impressions", async (string inn, TrancheImpressionRequest r, HttpContext http,
            AgentMandateService mandates, AlfaVovremya.Application.Feed.FeedService feed, CancellationToken ct) =>
        {
            await mandates.EnsureAsync(AgentAuth.Current(http), inn, MandateRights.PrepareApplications, ct);
            await feed.RecordTrancheImpressionAsync(inn, r.ImpressionId, ct);
            return Results.NoContent();
        }).Produces(204).WithSummary("Учесть видимый агенту совет по траншам");

        client.MapGet("", async (string inn, HttpContext http, AgentMandateService mandates, IBorrowerDataGateway gateway, CancellationToken ct) =>
        {
            await mandates.EnsureAsync(AgentAuth.Current(http), inn, MandateRights.ViewApplications, ct);
            var registration = await gateway.FindRegistrationAsync(inn, ct) ?? throw new NotFoundException("Компания не найдена");
            return new AgentCompanyDto(registration.Inn, registration.Ogrn, registration.Name, registration.Form, registration.Region, registration.Okved);
        }).WithSummary("Реквизиты клиента по действующему доступу");

        client.MapPost("/recommendations", async (string inn, RecommendationRequest r, HttpContext http, AgentMandateService mandates, ProductRecommender recommender, CancellationToken ct) =>
        {
            await mandates.EnsureAsync(AgentAuth.Current(http), inn, MandateRights.PrepareApplications, ct);
            var text = Endpoints.CheckedText(r.Text, NeedParser.MaxTextLength);
            var result = await recommender.RecommendAsync(inn, new NeedRequest(text, r.Purpose, r.Amount, r.TermMonths, r.Collateral), ct);
            // Условия — только если банк согласен ровно на запрошенное: «до N ₽» и контроферта раскрыли бы лимит (P1)
            return new AgentRecommendationDto(result.Need, result.Products.Select(p => new AgentProductDto(p.Product, p.Name, p.Eligible,
                AgentOffer.OnRequestedTerms(p.Outcome, p.Offer, result.Need.Amount, result.Need.TermMonths))).ToList());
        }).RequireRateLimiting("assistant").WithSummary("Подобрать продукт клиенту по его потребности");

        client.MapPost("/simulations", async (string inn, SimulationRequest r, HttpContext http, AgentMandateService mandates, CompanyInsightsService insights, CancellationToken ct) =>
        {
            await mandates.EnsureAsync(AgentAuth.Current(http), inn, MandateRights.PrepareApplications, ct);
            var terms = new LoanRequest(r.Product, r.Amount, r.TermMonths, r.Collateral, r.Umbrella, PledgeInput.From(r.CollateralType, r.CollateralValue));
            var decision = await insights.SimulateAsync(inn, terms, ct);
            return AgentSimulationDto.From(decision, r.Amount, r.TermMonths);
        }).RequireRateLimiting("simulations").WithSummary("Предварительный расчёт условий");

        client.MapPost("/applications", async (string inn, AgentDraftRequest r, HttpContext http, [FromHeader(Name = "Idempotency-Key")] string? key, AgentDraftService drafts, CancellationToken ct) =>
            ApplicationDto.ForAgent(await drafts.CreateAsync(AgentAuth.Current(http), inn, r.Terms(), key, ct)))
            .WithSummary("Создать черновик заявки");

        var app = client.MapGroup("/applications/{id:guid}");
        app.MapPut("/contact", async (string inn, Guid id, ContactRequest r, HttpContext http, AgentDraftService drafts, TimeProvider clock, CancellationToken ct) =>
            ApplicationDto.ForAgentAt(await drafts.SetContactAsync(AgentAuth.Current(http), inn, id, r.Agreement, r.ExpectedUpdate, ct), clock.GetUtcNow()))
            .WithSummary("Записать, перенести или завершить ожидание ответа по конкретной заявке");
        app.MapGet("", async (string inn, Guid id, HttpContext http, AgentDraftService drafts, TimeProvider clock, CancellationToken ct) =>
            ApplicationDto.ForAgentAt(await drafts.GetAsync(AgentAuth.Current(http), inn, id, ct), clock.GetUtcNow())).WithSummary("Карточка заявки агента");
        app.MapPut("", async (string inn, Guid id, AgentDraftRequest r, int? expectedRevision, HttpContext http, AgentDraftService drafts, CancellationToken ct) =>
            ApplicationDto.ForAgent(await drafts.UpdateAsync(AgentAuth.Current(http), inn, id, r.Terms(), r.ExpectedRevision ?? expectedRevision, ct))).WithSummary("Изменить условия черновика");
        app.MapPost("/send", async (string inn, Guid id, int? expectedRevision, string? checkToken, bool? acknowledgeWarnings,
            HttpContext http, AgentDraftService drafts, CancellationToken ct) =>
            ApplicationDto.ForAgent(await drafts.SendAsync(AgentAuth.Current(http), inn, id, ct, acknowledgeWarnings == true,
                new ViewedDraftChecks(expectedRevision, checkToken)))).WithSummary("Отправить просмотренную редакцию с результатами последней проверки");
        app.MapPost("/cancel", async (string inn, Guid id, HttpContext http, AgentDraftService drafts, CancellationToken ct) =>
            ApplicationDto.ForAgent(await drafts.DeleteAsync(AgentAuth.Current(http), inn, id, ct))).WithSummary("Отменить свой черновик");
        app.MapGet("/hint", (string inn, Guid id, HttpContext http, AgentCopilot copilot, IConfiguration config, CancellationToken ct) =>
        {
            AlfaVovremya.Domain.Autonomy.AutonomyPolicy.Ensure(ActorRole.Agent, "Hint", config.GetValue("Ai:MaxAutonomy", 3));
            return AiReplyStream.RespondAsync<AiPoints>(http, preview => copilot.HintAsync(AgentAuth.Current(http), inn, id, ct, preview), ct);
        })
            .Produces<AiPoints>(200, "application/json", AiReplyStream.MediaType)
            .RequireRateLimiting("assistant").WithSummary("Что подготовить по заявке");

        app.MapGet("/loan", async (string inn, Guid id, HttpContext http, AgentDraftService drafts, ILoanRepository loans, CancellationToken ct) =>
        {
            var actor = AgentAuth.Current(http);
            await drafts.GetAsync(actor, inn, id, ct);
            var loan = (await loans.ListByCompanyAsync(inn, ct)).FirstOrDefault(l => l.ApplicationId == id && l.AgentId == actor.Id)
                ?? throw new NotFoundException("Кредит не найден");
            return new AgentLoanStatusDto(loan.Status == LoanStatus.Closed ? "CLOSED" : "ACTIVE");
        }).WithSummary("Статус выданного кредита для агента");

        app.MapPost("/documents", async (string inn, Guid id, HttpContext http, IFormFile file, [FromForm] string? kind, AgentDraftService drafts, CancellationToken ct) =>
        {
            var actor = AgentAuth.Current(http);
            await drafts.GetAsync(actor, inn, id, ct, MandateRights.UploadDocuments);
            if (file.Length > DocumentPolicy.MaxSizeBytes) return Results.Problem("Файл больше 5 МБ", statusCode: 413);

            var uploaded = new UploadedFile(file.FileName, file.ContentType, file.Length, file.OpenReadStream, Endpoints.ParseEnum<DocumentKind>(kind));
            return Results.Ok(ApplicationDto.ForAgent(await drafts.UploadDocumentAsync(actor, inn, id, uploaded, ct)));
        }).DisableAntiforgery().Accepts<IFormFile>("multipart/form-data").Produces<ApplicationDto>().Problems(413).WithSummary("Загрузить документ по запросу банка");

        agent.MapDraftChecks();
        agent.MapAgentAutonomy();
    }

    private sealed record CompanyNames(string Full, string? Short);

    /// <summary>Название из реестра, в памяти — полчаса. Реестр молчит — список откроется с одним ИНН.</summary>
    private static async Task<CompanyNames?> NameAsync(IBorrowerDataGateway gateway, IMemoryCache cache, string inn, CancellationToken ct)
    {
        var key = $"agent-client-name:{inn}";
        if (cache.TryGetValue(key, out CompanyNames? known)) return known;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            if (await gateway.FindRegistrationAsync(inn, limit.Token) is not { } company) return null;
            return cache.Set(key, new CompanyNames(company.Name, company.ShortName), TimeSpan.FromMinutes(30));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is ExternalSourceUnavailableException or OperationCanceledException)
        {
            return null;
        }
    }

    private static int Priority(StepAction action) => action switch
    {
        StepAction.UploadDocuments => 0,
        StepAction.FixDraft => 1,
        _ => 2,
    };
}
