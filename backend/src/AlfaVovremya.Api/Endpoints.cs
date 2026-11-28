using AlfaVovremya.Application;
using AlfaVovremya.Application.Ai;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Recommendations;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.Infrastructure.Persistence;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using AlfaVovremya.Application.Offers;

namespace AlfaVovremya.Api;

public static class Endpoints
{
    // Компанию определяет токен клиента; имя человека в компании — подпись в журнале из демо-заголовка (в целевой схеме — из OIDC).
    private const string DemoUserHeader = "X-Demo-User";
    private const string IdempotencyHeader = "Idempotency-Key";

    // Коды problem+json для контракта OpenAPI — те, что эндпоинты действительно отдают (см. ProblemExceptionHandler)
    private const int BadRequest = StatusCodes.Status400BadRequest;          // битый JSON, неверный enum
    private const int NotFound = StatusCodes.Status404NotFound;              // нет компании, заявки или документа
    private const int Conflict = StatusCodes.Status409Conflict;              // заявку одновременно изменили (xmin), повтор запроса
    private const int Unprocessable = StatusCodes.Status422UnprocessableEntity; // бизнес-правило: ИНН, статус, условия
    private const int TooManyRequests = StatusCodes.Status429TooManyRequests;
    private const int Unavailable = StatusCodes.Status503ServiceUnavailable; // внешний источник недоступен

    private static async Task<ApplicationDto> ChangeOwnedAsync(string inn, Guid id, IServiceScopeFactory scopes,
        Func<LoanApplicationService, Task<LoanApplication>> change, CancellationToken ct)
    {
        uint? originalVersion = null;
        for (var attempt = 0; ; attempt++)
        {
            await using var scope = scopes.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<LoanApplicationService>();
            var owned = await service.GetOwnedAsync(inn, id, ct);
            originalVersion ??= owned.Version;
            if (owned.Version != originalVersion)
                throw new DbUpdateConcurrencyException("Заявка изменилась. Обновите карточку перед повтором");
            try { return ApplicationDto.ForClient(await change(service)); }
            catch (S3CommitConflictException) when (attempt < 7)
            {
                // The object changed. The next attempt checks the owner and the original application version.
                await WaitForWriterAsync(attempt, ct);
            }
            catch (DbUpdateConcurrencyException ex) when (ex is not S3CommitConflictException && attempt < 3)
            {
                // A background check may have updated a child record from the previous draft revision.
                await Task.Delay(20 * (attempt + 1), ct);
            }
        }
    }

    internal static Task WaitForWriterAsync(int attempt, CancellationToken ct)
    {
        var ceiling = 40 << Math.Min(attempt, 4);
        return Task.Delay(Random.Shared.Next(ceiling / 2, ceiling + 1), ct);
    }

    public static void MapApi(this WebApplication app, HostSurfaces surfaces)
    {
        var api = app.MapGroup("/api/v1");
        api.MapCollection(surfaces);
        if (surfaces.Client) MapClientApi(api);
        if (surfaces.Agent) api.MapAgentApi();
        if (surfaces.Bank) MapBankApi(api);
    }

    private static void MapClientApi(RouteGroupBuilder api)
    {
        api.MapGet("/products", () => ProductCatalog.All)
            .RequireRateLimiting("catalog")
            .CachedFor(60)
            .Produces<IReadOnlyList<CreditProduct>>()
            .WithTags("Каталог").WithSummary("Кредитные продукты для МСБ");

        var companies = api.MapGroup("/companies").WithTags("Компании");
        companies.MapGet("/", (CompanyInsightsService s, CancellationToken ct) => s.ListDemoCompaniesAsync(ct))
            .RequireRateLimiting("reads")
            .Problems(Unavailable, TooManyRequests)
            .WithSummary("Демо-компании (синтетические персоны)");
        companies.MapGet("/{inn}", async (string inn, CompanyInsightsService s, CancellationToken ct) =>
                CompanyProfileDto.From(await s.GetProfileAsync(inn, ct)))
            .RequireRateLimiting("client")
            .Problems(NotFound, Unprocessable, TooManyRequests, Unavailable)
            .RequiresClient()
            .WithSummary("Профиль компании для автозаполнения: ЕГРЮЛ + обороты");
        companies.MapGet("/{inn}/cashflow", async (string inn, CompanyInsightsService s, CancellationToken ct) =>
                CashflowDto.From(await s.GetCashflowAsync(inn, ct)))
            .RequireRateLimiting("client")
            .Problems(NotFound, Unprocessable, TooManyRequests, Unavailable)
            .RequiresClient()
            .WithSummary("Остаток: история 60 дней + прогноз 60 дней, кассовый разрыв и предложение радара");
        companies.MapPost("/{inn}/simulations", async (string inn, SimulationRequest r, CompanyInsightsService s, CancellationToken ct) =>
                DecisionDto.ForClient(await s.SimulateAsync(inn, new LoanRequest(r.Product, r.Amount, r.TermMonths, r.Collateral, r.Umbrella, r.Collateral ? PledgeInput.From(r.CollateralType, r.CollateralValue) : null), ct)))
            .RequireRateLimiting("simulations")
            .Problems(BadRequest, NotFound, Unprocessable, TooManyRequests, Unavailable)
            .RequiresClient()
            .WithSummary("Симулятор «а что если»: тот же движок решений, ничего не сохраняется");
        companies.MapPost("/{inn}/tranche-advice", (TrancheAdviceRequest r, TimeProvider clock) => r.Calculate(clock))
            .RequireRateLimiting("client")
            .Produces<TrancheAdviceResult>().Produces(StatusCodes.Status204NoContent)
            .Problems(BadRequest, Unprocessable, TooManyRequests)
            .RequiresClient()
            .WithSummary("Частями или одной суммой: совет по правилам, план и выгода в рублях. 204 — продукт только одной суммой");
        companies.MapPost("/{inn}/tranche-advice/impressions", async (string inn, TrancheImpressionRequest r,
            AlfaVovremya.Application.Feed.FeedService feed, CancellationToken ct) =>
        {
            await feed.RecordTrancheImpressionAsync(inn, r.ImpressionId, ct);
            return Results.NoContent();
        }).RequiresClient().RequireRateLimiting("client").Produces(204).Problems(BadRequest, Unprocessable, TooManyRequests)
            .WithSummary("Учесть видимый клиенту совет по траншам");
        companies.MapPost("/{inn}/recommendations", (string inn, RecommendationRequest r, ProductRecommender s, CancellationToken ct) =>
                s.RecommendAsync(inn, new NeedRequest(CheckedText(r.Text, NeedParser.MaxTextLength), r.Purpose, r.Amount, r.TermMonths, r.Collateral), ct))
            .RequireRateLimiting("assistant")
            .Problems(BadRequest, NotFound, Unprocessable, TooManyRequests, Unavailable)
            .RequiresClient()
            .WithSummary("Подбор продуктов: текст разбирает локальная LLM по JSON-схеме (или правила), ранжирование P(одобрения) × ценность для клиента");

        companies.MapGet("/{inn}/applications", async (string inn, LoanApplicationService s, CancellationToken ct) =>
                (await s.ListByCompanyAsync(inn, ct)).Select(ApplicationDto.ForClient))
            .RequireRateLimiting("client")
            .Problems(Unprocessable, TooManyRequests)
            .RequiresClient()
            .WithTags("Заявки").WithSummary("Заявки компании");
        companies.MapPost("/{inn}/applications", async (
                string inn,
                SubmitApplicationRequest r,
                [FromHeader(Name = IdempotencyHeader)] string? idempotencyKey,
                [FromHeader(Name = DemoUserHeader)] string? user,
                IServiceScopeFactory scopes,
                CancellationToken ct) =>
            {
                // Тело без согласий или цели — ошибка клиента (422), а не NullReferenceException (500)
                var consents = r.Consents ?? throw new DomainException("Передайте согласия (consents): на запрос в БКИ, обработку персональных данных и налоговой тайны");
                var command = new SubmitApplicationCommand(r.Product, r.Amount, r.TermMonths, r.Purpose ?? "", r.Collateral, r.Umbrella,
                    new ConsentSet(consents.CreditBureau, consents.PersonalData, consents.TaxData), r.Source,
                    PledgeInput.From(r.CollateralType, r.CollateralValue), r.Tranches, r.TrancheAdvice, r.OfferId);
                var key = Limit(idempotencyKey, 100);
                var actor = Actor(user);
                (LoanApplication application, bool replayed) result;
                for (var attempt = 0; ; attempt++)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var service = scope.ServiceProvider.GetRequiredService<LoanApplicationService>();
                    try
                    {
                        result = await service.SubmitOrReplayAsync(inn, command, actor, key, ct);
                        break;
                    }
                    catch (S3CommitConflictException) when (attempt < 7)
                    {
                        // The write was rejected. Run the key and open-application checks against the latest state.
                        await WaitForWriterAsync(attempt, ct);
                    }
                }
                var (application, replayed) = result;
                // Повтор с тем же ключом ничего не создал — 200 с той же заявкой
                return replayed
                    ? Results.Ok(ApplicationDto.ForClient(application))
                    : Results.Created($"/api/v1/companies/{application.CompanyInn}/applications/{application.Id}", ApplicationDto.ForClient(application));
            })
            .RequireRateLimiting("submissions")
            .Produces<ApplicationDto>(StatusCodes.Status201Created)
            .Produces<ApplicationDto>()
            .Problems(BadRequest, NotFound, Conflict, Unprocessable, TooManyRequests, Unavailable)
            .RequiresClient()
            .WithTags("Заявки").WithSummary("Отправить заявку (поддерживает заголовок Idempotency-Key)");

        // Заявка всегда адресуется через компанию: чужая заявка → 404 (защита от BOLA/IDOR).
        // В прототипе компания берётся из пути; в целевой версии — из токена OIDC, и путь сверяется с ним.
        var owned = api.MapGroup("/companies/{inn}/applications/{id:guid}").WithTags("Заявки").RequiresClient()
            .RequireRateLimiting("client").Problems(TooManyRequests);
        owned.MapGet("", async (string inn, Guid id, LoanApplicationService s, CancellationToken ct) =>
                ApplicationDto.ForClient(await s.GetOwnedAsync(inn, id, ct)))
            .Problems(NotFound, Unprocessable)
            .WithSummary("Заявка компании: статус, журнал, паспорт решения, проверки источников");
        owned.MapPut("/draft", async (string inn, Guid id, int revision, ApplicationSource source, AgentDraftRequest r,
            [FromHeader(Name = DemoUserHeader)] string? user, LoanApplicationService s, CancellationToken ct) =>
            ApplicationDto.ForClient(await s.SaveClientDraftAsync(inn, id, revision, r.Terms(), source, Actor(user), ct)))
            .WithSummary("Сохранить клиентский черновик");
        static async Task<LoanApplication> OwnDraft(string inn, Guid id, LoanApplicationService s, CancellationToken ct)
        {
            var app = await s.GetOwnedAsync(inn, id, ct);
            return app.Channel == ApplicationChannel.Direct && app.Status == ApplicationStatus.Draft ? app : throw new NotFoundException("Черновик не найден");
        }
        owned.MapGet("/draft/checks", async (string inn, Guid id, LoanApplicationService s, AlfaVovremya.Application.Agents.IDraftCheckStore checks, CancellationToken ct) =>
            await checks.ReadAsync(await OwnDraft(inn, id, s, ct), ct)).WithSummary("Проверки клиентского черновика");
        owned.MapPost("/draft/checks/retry", async (string inn, Guid id, LoanApplicationService s, AlfaVovremya.Application.Agents.IDraftCheckStore checks, CancellationToken ct) =>
            await checks.RetryAsync(await OwnDraft(inn, id, s, ct), ct)).WithSummary("Повторить проверки клиентского черновика");
        owned.MapPost("/documents", async (string inn, Guid id, IFormFile file, [FromForm] string? kind, [FromHeader(Name = DemoUserHeader)] string? user, IServiceScopeFactory scopes, CancellationToken ct) =>
            {
                if (file.Length > DocumentPolicy.MaxSizeBytes) return Results.Problem("Файл больше 5 МБ", statusCode: 413);
                var upload = new UploadedFile(file.FileName, file.ContentType, file.Length, file.OpenReadStream, ParseEnum<DocumentKind>(kind));
                return Results.Ok(await ChangeOwnedAsync(inn, id, scopes, s => s.UploadDocumentAsync(id, upload, Actor(user), ct), ct));
            })
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .Produces<ApplicationDto>()
            .Problems(BadRequest, NotFound, Conflict, StatusCodes.Status413PayloadTooLarge, Unprocessable)
            .WithSummary("Загрузить документ (PDF/JPG/PNG/CSV/TXT до 5 МБ); kind: BANK_STATEMENT | OTHER");
        owned.MapPost("/offer/accept", (string inn, Guid id, [FromHeader(Name = DemoUserHeader)] string? user, IServiceScopeFactory scopes, CancellationToken ct) =>
                ChangeOwnedAsync(inn, id, scopes, s => s.AcceptOfferAsync(id, Actor(user), ct), ct))
            .Problems(NotFound, Conflict, Unprocessable)
            .WithSummary("Принять оферту (одобрение или контрпредложение)");
        owned.MapPost("/sign", (string inn, Guid id, [FromHeader(Name = DemoUserHeader)] string? user, IServiceScopeFactory scopes, CancellationToken ct) =>
                ChangeOwnedAsync(inn, id, scopes, s => s.SignAsync(id, Actor(user), ct), ct))
            .Problems(NotFound, Conflict, Unprocessable)
            .WithSummary("Подписать оферту (в прототипе без step-up подтверждения)");
        owned.MapPost("/cancel", (string inn, Guid id, [FromHeader(Name = DemoUserHeader)] string? user, IServiceScopeFactory scopes, CancellationToken ct) =>
                ChangeOwnedAsync(inn, id, scopes, s => s.CancelAsync(id, Actor(user), ct), ct))
            .Problems(NotFound, Conflict, Unprocessable)
            .WithSummary("Отменить заявку");
        owned.MapGet("/explanation", async (string inn, Guid id, LoanApplicationService s, DecisionExplainer explainer, CancellationToken ct) =>
                await explainer.ExplainAsync(await s.GetOwnedAsync(inn, id, ct), ct))
            .WithTags("ИИ")
            .Problems(NotFound, Unprocessable)
            .WithSummary("Решение по заявке простыми словами (только по reason codes паспорта решения)");

        var ai = api.MapGroup("").WithTags("ИИ");

        ai.MapGet("/ai/status", async (ILlmClient llm, CancellationToken ct) =>
            {
                var available = await llm.IsAvailableAsync(ct);
                return new AiStatusDto(available, llm.Model, available ? "llm" : "rules");
            })
            .RequireRateLimiting("catalog")
            .CachedFor(60)
            .WithSummary("Доступна ли локальная LLM (иначе ассистент работает в режиме правил)");
        ai.MapPost("/companies/{inn}/assistant", (string inn, AssistantRequest r, HttpContext http, CreditAssistant assistant, CancellationToken ct) =>
                AiReplyStream.RespondAsync<AssistantReply>(http, preview => assistant.AskAsync(inn, r.Message ?? "", r.History ?? [], ct, preview), ct))
            .Produces<AssistantReply>(200, "application/json", AiReplyStream.MediaType)
            .RequireRateLimiting("assistant")
            .Problems(BadRequest, NotFound, Unprocessable, TooManyRequests)
            .RequiresClient()
            .WithSummary("Кредитный ассистент: LLM с инструментами (прогноз, симулятор, заявки, черновик). Ничего не отправляет сам");

        companies.MapGet("/{inn}/demo-statement", async (string inn, IBorrowerDataGateway gateway, IConfiguration config, TimeProvider clock, CancellationToken ct) =>
            {
                // Синтетическая выписка «из банк-клиента другого банка»: на стенде предпринимателю негде её скачать.
                // Как и остальные демо-методы — только на демо-стенде
                if (!config.GetValue("Demo:AllowStatement", false)) return Results.NotFound();
                var company = await gateway.FindRegistrationAsync(new Inn(inn).Value, ct) ?? throw new NotFoundException($"Компания с ИНН {inn} не найдена");
                var account = await gateway.GetAccountProfileAsync(company.Inn, ct);
                var content = DemoStatement.Build(company, account, DateOnly.FromDateTime(clock.GetLocalNow().DateTime));
                return Results.File(content, "text/plain; charset=windows-1251", $"kl_to_1c_{company.Inn}.txt");
            })
            .RequiresClient()
            .Produces(StatusCodes.Status200OK, typeof(string), "text/plain")
            .RequireRateLimiting("client")
            .Problems(NotFound, Unprocessable, TooManyRequests, Unavailable)
            .WithTags("Демо").WithSummary("Демо-выписка компании в формате 1CClientBankExchange за 6 месяцев (как выгрузка из банк-клиента)");

        api.MapClientSession();
        api.MapClientAgentApi();
        api.MapClientDraftChecks();
        api.MapLoanApi();
        api.MapOfferApi();
        api.MapFeedApi();
    }

    private static void MapBankApi(RouteGroupBuilder api)
    {
        api.MapGet("/backoffice/products", () => ProductCatalog.All)
            .RequiresStaff(BackofficeAuth.AnyStaffPolicy)
            .RequireRateLimiting("catalog")
            .Produces<IReadOnlyList<CreditProduct>>()
            .WithTags("Каталог").WithSummary("Каталог продуктов в кабинете банка");

        var backoffice = api.MapGroup("/backoffice").WithTags("Бэк-офис").RequiresAnalyst();
        backoffice.MapGet("/applications", async (string? status, LoanApplicationService s, CancellationToken ct) =>
                (await s.ListForBackofficeAsync(ParseEnum<ApplicationStatus>(status), ct)).Select(ApplicationDto.From))
            .WithSummary("Очередь заявок: сначала задержанные конвейером и ожидающие аналитика");
        backoffice.MapGet("/applications/attention", async (LoanApplicationService s, CancellationToken ct) =>
                (await s.ListStalledAsync(ct)).Select(ApplicationDto.From))
            .WithSummary("Требуют внимания: конвейер исчерпал повторы шага (dead letter), заявка ждёт перезапуска");
        backoffice.MapPost("/applications/{id:guid}/retry", async (Guid id, ClaimsPrincipal user, LoanApplicationService s, CancellationToken ct) =>
                ApplicationDto.From(await s.RetryPipelineAsync(id, BackofficeAuth.Actor(user), ct, BackofficeAuth.Login(user))))
            .Problems(NotFound, Conflict, Unprocessable)
            .WithSummary("Повторить задержанный шаг конвейера: новый шаг для текущего статуса, счётчик повторов с нуля");
        backoffice.MapGet("/applications/{id:guid}", async (Guid id, LoanApplicationService s, CancellationToken ct) =>
            {
                var a = await s.GetAsync(id, ct);
                return new BackofficeApplicationDto(ApplicationDto.From(a), a.Snapshot, await s.ClientDebtAsync(a, ct));
            })
            .Problems(NotFound)
            .WithSummary("Карточка заявки со снимком данных источников");
        backoffice.MapGet("/applications/{id:guid}/documents/{documentId:guid}", async (Guid id, Guid documentId, LoanApplicationService s, IDocumentStore store, CancellationToken ct) =>
            {
                var document = (await s.GetAsync(id, ct)).Documents.FirstOrDefault(d => d.Id == documentId)
                    ?? throw new NotFoundException($"Документ {documentId} не найден в заявке");
                var content = await store.OpenAsync(documentId, ct) ?? throw new NotFoundException("Файл документа не сохранён");
                return Results.File(content, document.ContentType, document.FileName);
            })
            .Produces(StatusCodes.Status200OK, typeof(byte[]), "application/octet-stream")
            .Problems(NotFound)
            .WithSummary("Скачать загруженный клиентом документ (выписку) — аналитик сверяет её с итогами разбора");
        backoffice.MapPost("/applications/{id:guid}/decision", async (Guid id, UnderwriterDecisionRequest r, ClaimsPrincipal user, LoanApplicationService s, CancellationToken ct) =>
                ApplicationDto.From(await s.DecideAsync(id, r.Verdict, BackofficeAuth.Actor(user), r.Comment, ct, r.Terms, BackofficeAuth.Login(user))))
            .Problems(BadRequest, NotFound, Conflict, Unprocessable)
            .WithSummary("Решение андеррайтера по заявке в статусе MANUAL_REVIEW");
        backoffice.MapPost("/applications/{id:guid}/decision/preview", async (Guid id, DecisionPreviewRequest r, LoanApplicationService s, CancellationToken ct) =>
                await s.PreviewCounterOfferAsync(id, new UnderwriterTerms(r.Amount, r.TermMonths, r.Rate, r.Tranches), ct))
            .Problems(BadRequest, NotFound, Unprocessable)
            .WithSummary("Предпросмотр контроферты: платёж, минимальная ставка и причина отказа. Ничего не меняет");

        var ai = api.MapGroup("").WithTags("ИИ");

        ai.MapGet("/backoffice/ai-actions", async (AlfaVovremya.Application.Autonomy.AgentAutopilot autopilot, CancellationToken ct) => (await autopilot.JournalAsync(ct)).Select(AiActionDto.From))
            .RequiresAnalyst()
            .WithSummary("Журнал автономии: что предложил ИИ, на каком уровне и что решил человек");
        ai.MapGet("/ai/status", async (ILlmClient llm, CancellationToken ct) =>
            {
                var available = await llm.IsAvailableAsync(ct);
                return new AiStatusDto(available, llm.Model, available ? "llm" : "rules");
            })
            .RequireRateLimiting("catalog")
            .CachedFor(60)
            .WithSummary("Доступна ли локальная LLM (иначе ассистент работает в режиме правил)");
        ai.MapPost("/companies/{inn}/assistant", (string inn, AssistantRequest r, HttpContext http, CreditAssistant assistant, CancellationToken ct) =>
                AiReplyStream.RespondAsync<AssistantReply>(http, preview => assistant.AskAsync(inn, string.IsNullOrWhiteSpace(r.Message) ? throw new DomainException("Введите вопрос") : CheckedText(r.Message, 1000)! , r.History ?? [], ct, preview), ct))
            .Produces<AssistantReply>(200, "application/json", AiReplyStream.MediaType)
            .RequireRateLimiting("assistant")
            .Problems(BadRequest, NotFound, Unprocessable, TooManyRequests)
            .RequiresClient()
            .WithSummary("Кредитный ассистент: LLM с инструментами (прогноз, симулятор, заявки, черновик). Ничего не отправляет сам");
        ai.MapGet("/backoffice/applications/{id:guid}/copilot", async (Guid id, LoanApplicationService s, UnderwriterCopilot copilot, CancellationToken ct) =>
                await copilot.SummarizeAsync(await s.GetAsync(id, ct), ct))
            .RequiresAnalyst()
            .Problems(NotFound)
            .WithSummary("Сводка рисков для андеррайтера. Решение остаётся за человеком");

        api.MapPost("/demo/reset", async (IConfiguration config, AppDbContext db, DemoData demo, SoftCheckCache softChecks, CancellationToken ct) =>
            {
                // Только для демо-стенда: на проде выключается Demo:AllowReset=false
                if (!config.GetValue("Demo:AllowReset", false)) return Results.NotFound();
                softChecks.Clear();
                await db.Outbox.ExecuteDeleteAsync(ct);
                await db.AiActions.ExecuteDeleteAsync(ct);
                await db.DocumentContents.ExecuteDeleteAsync(ct);
                await db.DocumentObjects.ExecuteDeleteAsync(ct); // сами файлы в хранилище уберёт DocumentSweep
                await db.Notifications.ExecuteDeleteAsync(ct);
                await db.AgentMandates.ExecuteDeleteAsync(ct);
                await db.BankOffers.ExecuteDeleteAsync(ct);
                await db.OfferCampaigns.ExecuteDeleteAsync(ct);
                await db.OfferPreferences.ExecuteDeleteAsync(ct);
                await db.Applications.ExecuteDeleteAsync(ct); // вместе с журналом и вознаграждениями (каскад)
                await FeedSeeder.ResetAsync(db, ct);
                await demo.SeedAsync(ct);
                return Results.NoContent();
            })
            .RequiresAnalyst()
            .RequireRateLimiting("reads")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(NotFound)
            .WithTags("Демо").WithSummary("Сбросить демо-данные: заявка завода в очереди, доступы и заявки демо-агентов на разных этапах");

        api.MapPost("/demo/companies", async (DemoCompanyRequest r, IHttpClientFactory http, IConfiguration config, IOfferRepository offers, CancellationToken ct) =>
            {
                // Компания теста: своя у каждого, поэтому тесты не зависят друг от друга. Только на демо-стенде, как сброс
                if (!config.GetValue("Demo:AllowReset", false)) return Results.NotFound();
                var baseUrl = (config["External:BaseUrl"] ?? "http://localhost:5080/").TrimEnd('/');
                var inn = new Inn(r.Inn).Value;
                using var response = await http.CreateClient().PostAsJsonAsync($"{baseUrl}/admin/companies", new { inn, r.Template }, ct);
                if (!response.IsSuccessStatusCode) return Results.NotFound();
                await offers.QueueScanAsync(inn, ct);
                return Results.NoContent();
            })
            .RequiresAnalyst()
            .RequireRateLimiting("reads")
            .Produces(StatusCodes.Status204NoContent).Produces(NotFound)
            .Problems(BadRequest, Unprocessable)
            .WithTags("Демо").WithSummary("Добавить компанию по образцу демо-персоны (template: coffee | logistics | construction | retail | factory)");

        api.MapPost("/demo/faults", async (FaultRequest r, IHttpClientFactory http, IConfiguration config, SoftCheckCache softChecks, CancellationToken ct) =>
            {
                // Прокси к mock-external: переключатель «БКИ недоступно» из демо-панели. Только на демо-стенде, как и сброс
                if (!config.GetValue("Demo:AllowReset", false)) return Results.NotFound();
                if (!DemoFaultSources.Contains(r.Source) || !DemoFaultModes.Contains(r.Mode))
                    return Results.Problem("Источник: bki|egrul|pb|girbo|rko, режим: ok|down|slow", statusCode: StatusCodes.Status400BadRequest);
                // Переключатель сбоя на стенде виден сразу: кэш мягкой оценки сбрасываем
                softChecks.Clear();
                var client = http.CreateClient();
                var baseUrl = (config["External:BaseUrl"] ?? "http://localhost:5080/").TrimEnd('/');
                using var response = await client.PostAsJsonAsync($"{baseUrl}/admin/faults", r, ct);
                return Results.Content(await response.Content.ReadAsStringAsync(ct), "application/json", statusCode: (int)response.StatusCode);
            })
            .RequiresAnalyst()
            .RequireRateLimiting("reads")
            .Produces<Dictionary<string, string>>() // режимы источников: { "bki": "down", … }
            .Produces(NotFound)
            .Problems(BadRequest)
            .WithTags("Демо").WithSummary("Имитация сбоя внешнего источника (source: bki|egrul|pb|girbo|rko; mode: ok|down|slow)");

        api.MapBackofficeAuth();
        api.MapBankNotifications();
        api.MapBankLoanApi();
        api.MapBankOfferApi();
        api.MapBankFeedApi();
        api.MapMetricsApi();
    }

    private static readonly HashSet<string> DemoFaultSources = new(StringComparer.OrdinalIgnoreCase) { "bki", "egrul", "pb", "girbo", "rko" };
    private static readonly HashSet<string> DemoFaultModes = new(StringComparer.OrdinalIgnoreCase) { "ok", "down", "slow" };

    /// <summary>Только для аналитика. Без токена — 401, токен другой роли (маркетинг) — 403; оба problem+json.</summary>
    internal static TBuilder RequiresAnalyst<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.RequiresStaff(BackofficeAuth.Policy);

    /// <summary>Сотрудник банка с политикой policy (аналитик, маркетинг). Без токена — 401, чужая роль — 403; оба problem+json.</summary>
    internal static TBuilder RequiresStaff<TBuilder>(this TBuilder builder, string policy) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(policy).Problems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden);

    /// <summary>Описывает в OpenAPI ответы problem+json (RFC 9457) с перечисленными кодами.</summary>
    /// <summary>Ответ без персональных данных, одинаковый для всех: браузер берёт его из кэша, а не спрашивает на каждой странице.</summary>
    private static RouteHandlerBuilder CachedFor(this RouteHandlerBuilder builder, int seconds) =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = $"public, max-age={seconds}";
            return await next(context);
        });

    internal static TBuilder Problems<TBuilder>(this TBuilder builder, params int[] statusCodes) where TBuilder : IEndpointConventionBuilder
    {
        foreach (var status in statusCodes)
            builder.WithMetadata(new ProducesResponseTypeAttribute(typeof(ProblemDetails), status, "application/problem+json"));
        return builder;
    }

    /// <summary>Enum из query/формы: принимаем и "MANUAL_REVIEW" (как в JSON), и "ManualReview".</summary>
    internal static T? ParseEnum<T>(string? value) where T : struct, Enum =>
        Enum.TryParse<T>(value?.Replace("_", ""), ignoreCase: true, out var parsed) ? parsed : null;

    /// <summary>
    /// Автор действия клиента в журнале: «Клиент» или «Клиент (назвался: …)». Имя в заголовке передаётся
    /// URL-кодированным: значения HTTP-заголовков — только ASCII. По тому же правилу пишет и демо-сид.
    /// </summary>
    internal static string Actor(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return ClientActor;
        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(header.Trim());
        }
        catch (UriFormatException)
        {
            decoded = header.Trim();
        }
        var clean = new string(decoded.Where(c => !char.IsControl(c)).ToArray()).Trim();
        // Токен подтверждает компанию, но не человека в ней — имя задаёт заголовок. Поэтому в журнале автор всегда «Клиент»,
        // а имя из заголовка — только подпись: выдать себя за аналитика или конвейер нельзя
        return Limit(clean, 80) is { Length: > 0 } name && name != ClientActor ? $"{ClientActor} (назвался: {name})" : ClientActor;
    }

    private const string ClientActor = "Клиент";

    internal static string? CheckedText(string? value, int max) => value?.Length > max
        ? throw new DomainException($"Текст — до {max} символов") : value;

    private static string? Limit(string? value, int max) => value is null ? null : value.Length > max ? value[..max] : value;
}
