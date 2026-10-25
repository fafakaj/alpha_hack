using AlfaVovremya.Application;
using AlfaVovremya.Application.Ai;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Backoffice;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Feed;
using AlfaVovremya.Application.Recommendations;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.Infrastructure.Persistence;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Api;

public static class Endpoints
{
    private const string IdempotencyHeader = "Idempotency-Key";

    public static void MapApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1");

        api.MapGet("/products", () => ProductCatalog.All)
            .WithTags("Каталог").WithSummary("Кредитные продукты для МСБ (из credit-policy.json)");
        api.MapGet("/policy", () => PolicyDto.Current)
            .WithTags("Каталог").WithSummary("Действующая кредитная политика: версия, пороги DSCR, LGD, LTV, поручительство, продукты");

        api.MapBackofficeAuth();

        var demo = api.MapGroup("/companies").WithTags("Компании");
        demo.MapGet("/", (CompanyInsightsService s, CancellationToken ct) => s.ListDemoCompaniesAsync(ct))
            .WithSummary("Демо-компании (синтетические персоны). Войти можно и по любому корректному ИНН — mock-external сгенерирует компанию");

        // Кабинет: только вошедший клиент своей компании (или аналитик). Чужая компания → 404 (защита от BOLA/IDOR)
        var companies = api.MapGroup("/companies/{inn}")
            .WithTags("Компании")
            .RequireAuthorization(BackofficeAuth.ClientPolicy)
            .AddEndpointFilter(async (context, next) =>
            {
                var inn = context.HttpContext.GetRouteValue("inn") as string ?? "";
                return BackofficeAuth.Owns(context.HttpContext.User, inn)
                    ? await next(context)
                    : Results.Problem("Не найдено", statusCode: StatusCodes.Status404NotFound);
            });

        companies.MapGet("", async (string inn, CompanyInsightsService s, CancellationToken ct) =>
                CompanyProfileDto.From(await s.GetProfileAsync(inn, ct)))
            .Problems(404).WithSummary("Профиль компании для автозаполнения: ЕГРЮЛ + обороты");
        companies.MapGet("/cashflow", async (string inn, CompanyInsightsService s, CancellationToken ct) =>
                CashflowDto.From(await s.GetCashflowAsync(inn, ct)))
            .Problems(404, 503).WithSummary("Остаток: история 60 дней + прогноз 60 дней, кассовый разрыв и предложение радара");
        companies.MapPost("/simulations", (string inn, SimulationRequest r, CompanyInsightsService s, CancellationToken ct) =>
                s.SimulateAsync(inn, new LoanRequest(r.Product, r.Amount, r.TermMonths, r.Collateral, r.Umbrella, r.CollateralValue), ct))
            .RequireRateLimiting("simulations")
            .Problems(404, 422, 429, 503)
            .WithSummary("Симулятор «а что если»: тот же движок решений, ничего не сохраняется");
        companies.MapPost("/recommendations", (string inn, RecommendationRequest r, ProductRecommender s, CancellationToken ct) =>
                s.RecommendAsync(inn, new NeedRequest(Limit(r.Text, NeedParser.MaxTextLength), r.Purpose, r.Amount, r.TermMonths, r.Collateral), ct))
            .RequireRateLimiting("assistant")
            .Problems(404, 429, 503)
            .WithSummary("Подбор продуктов: текст разбирает локальная LLM по JSON-схеме (или правила), ранжирование P(одобрения) × ценность для клиента");
        companies.MapGet("/feed", (string inn, FeedService s, CancellationToken ct) => s.BuildAsync(inn, ct))
            .WithTags("Лента").Problems(404, 503)
            .WithSummary("Персональная лента: радар, статусы заявок и материалы контент-системы, у каждой карточки — «почему я это вижу»");
        companies.MapPost("/feed/events", async (string inn, FeedEventsRequest r, FeedService s, CancellationToken ct) =>
            {
                await s.RecordAsync(inn, r.Events ?? [], ct);
                return Results.NoContent();
            })
            .WithTags("Лента").Problems(422)
            .WithSummary("Журнал ленты: показы и клики карточек (для метрик пилота и конверсии радара)");

        companies.MapGet("/applications", async (string inn, LoanApplicationService s, CancellationToken ct) =>
                (await s.ListByCompanyAsync(inn, ct)).Select(ApplicationDto.From))
            .WithTags("Заявки").WithSummary("Заявки компании");
        companies.MapPost("/applications", async (
                string inn,
                SubmitApplicationRequest r,
                [FromHeader(Name = IdempotencyHeader)] string? idempotencyKey,
                ClaimsPrincipal user,
                LoanApplicationService s,
                CancellationToken ct) =>
            {
                var command = new SubmitApplicationCommand(r.Product, r.Amount, r.TermMonths, r.Purpose, r.Collateral, r.Umbrella,
                    new ConsentSet(r.Consents.CreditBureau, r.Consents.PersonalData, r.Consents.TaxData), r.Source, r.CollateralValue);
                var application = await s.SubmitAsync(inn, command, BackofficeAuth.ClientActor(user), Limit(idempotencyKey, 100), ct);
                return Results.Created($"/api/v1/companies/{application.CompanyInn}/applications/{application.Id}", ApplicationDto.From(application));
            })
            .RequireRateLimiting("submissions")
            .Produces<ApplicationDto>(StatusCodes.Status201Created)
            .Problems(404, 409, 422, 429)
            .WithTags("Заявки").WithSummary("Отправить заявку (поддерживает заголовок Idempotency-Key)");

        var owned = companies.MapGroup("/applications/{id:guid}").WithTags("Заявки");
        owned.MapGet("", async (string inn, Guid id, LoanApplicationService s, CancellationToken ct) =>
                ApplicationDto.From(await s.GetOwnedAsync(inn, id, ct)))
            .Problems(404);
        owned.MapPost("/documents", async (string inn, Guid id, IFormFile file, [FromForm] string? kind, ClaimsPrincipal user, LoanApplicationService s, CancellationToken ct) =>
            {
                if (file.Length > DocumentPolicy.MaxSizeBytes) return Results.Problem("Файл больше 5 МБ", statusCode: 413);
                await s.GetOwnedAsync(inn, id, ct);
                using var buffer = new MemoryStream();
                await file.CopyToAsync(buffer, ct);
                var application = await s.UploadDocumentAsync(id, new UploadedFile(file.FileName, file.ContentType, buffer.ToArray(), ParseEnum<DocumentKind>(kind)), BackofficeAuth.ClientActor(user), ct);
                return Results.Ok(ApplicationDto.From(application));
            })
            .DisableAntiforgery()
            .Produces<ApplicationDto>()
            .Problems(404, 413, 422)
            .WithSummary("Загрузить документ (до 5 МБ): выписка в формате 1С или CSV разбирается в профиль оборотов; PDF — дополнительный документ");
        owned.MapPost("/offer/accept", async (string inn, Guid id, ClaimsPrincipal user, LoanApplicationService s, CancellationToken ct) =>
            {
                await s.GetOwnedAsync(inn, id, ct);
                return ApplicationDto.From(await s.AcceptOfferAsync(id, BackofficeAuth.ClientActor(user), ct));
            })
            .Problems(404, 409, 422);
        owned.MapPost("/sign", async (string inn, Guid id, SignRequest? r, ClaimsPrincipal user, LoanApplicationService s, CancellationToken ct) =>
            {
                await s.GetOwnedAsync(inn, id, ct);
                return ApplicationDto.From(await s.SignAsync(id, BackofficeAuth.ClientActor(user), r?.OfferDigest, ct));
            })
            .Problems(404, 409, 422)
            .WithSummary("Подписать оферту: клиент подтверждает отпечаток условий (offerDigest из карточки заявки)");
        owned.MapPost("/cancel", async (string inn, Guid id, ClaimsPrincipal user, LoanApplicationService s, CancellationToken ct) =>
            {
                await s.GetOwnedAsync(inn, id, ct);
                return ApplicationDto.From(await s.CancelAsync(id, BackofficeAuth.ClientActor(user), ct));
            })
            .Problems(404, 409, 422);
        owned.MapGet("/explanation", async (string inn, Guid id, LoanApplicationService s, DecisionExplainer explainer, CancellationToken ct) =>
                await explainer.ExplainAsync(await s.GetOwnedAsync(inn, id, ct), ct))
            .WithTags("ИИ")
            .Problems(404)
            .WithSummary("Решение по заявке простыми словами (только по reason codes паспорта решения)");

        var backoffice = api.MapGroup("/backoffice").WithTags("Бэк-офис").RequireAuthorization(BackofficeAuth.Policy);
        backoffice.MapGet("/applications", async (string? status, LoanApplicationService s, CancellationToken ct) =>
                (await s.ListForBackofficeAsync(ParseEnum<ApplicationStatus>(status), ct)).Select(ApplicationDto.From))
            .Problems(401, 403)
            .WithSummary("Очередь заявок: сначала ожидающие аналитика");
        backoffice.MapGet("/attention", async (LoanApplicationService s, CancellationToken ct) =>
                (await s.ListForBackofficeAsync(null, ct)).Where(a => a.PipelineIssue is not null && a.IsInPipeline).Select(ApplicationDto.From))
            .Problems(401, 403)
            .WithSummary("Требуют внимания: заявки, которые конвейер не может продвинуть (долгая недоступность источника, dead letter)");
        backoffice.MapGet("/applications/{id:guid}", async (Guid id, LoanApplicationService s, CancellationToken ct) =>
            {
                var a = await s.GetAsync(id, ct);
                return new BackofficeApplicationDto(ApplicationDto.From(a), a.Snapshot);
            })
            .Problems(401, 403, 404)
            .WithSummary("Карточка заявки со снимком данных источников");
        backoffice.MapGet("/applications/{id:guid}/documents/{documentId:guid}", async (Guid id, Guid documentId, LoanApplicationService s, IDocumentStore store, CancellationToken ct) =>
            {
                var a = await s.GetAsync(id, ct);
                var meta = a.Documents.FirstOrDefault(d => d.Id == documentId) ?? throw new NotFoundException("Документ не найден");
                var stored = await store.LoadAsync(documentId, ct) ?? throw new NotFoundException("Содержимое документа не найдено");
                return Results.File(stored.Content, stored.ContentType, meta.FileName);
            })
            .Problems(401, 403, 404)
            .WithSummary("Скачать документ заявки (выписку) — для проверки аналитиком");
        backoffice.MapPost("/applications/{id:guid}/decision", async (Guid id, UnderwriterDecisionRequest r, ClaimsPrincipal user, LoanApplicationService s, CancellationToken ct) =>
                ApplicationDto.From(await s.DecideAsync(id, r.Verdict, BackofficeAuth.Actor(user), Limit(r.Comment, 500), ct, r.Terms)))
            .Problems(401, 403, 404, 409, 422)
            .WithSummary("Решение андеррайтера по заявке в статусе MANUAL_REVIEW");
        backoffice.MapPost("/applications/{id:guid}/restart", async (Guid id, ClaimsPrincipal user, LoanApplicationService s, CancellationToken ct) =>
                ApplicationDto.From(await s.RestartPipelineAsync(id, BackofficeAuth.Actor(user), ct)))
            .Problems(401, 403, 404, 409, 422)
            .WithSummary("Перезапустить застрявший шаг конвейера");
        backoffice.MapGet("/metrics", (int? days, PilotMetricsService s, CancellationToken ct) => s.GetAsync(days ?? 30, ct))
            .Problems(401, 403)
            .WithSummary("Метрики пилота: воронка радара по журналу ленты, доля автоматических решений, время до решения, PSI модели");
        backoffice.MapGet("/feed/articles", (FeedContentService s, CancellationToken ct) => s.ListAsync(ct))
            .WithTags("Лента").Problems(401, 403)
            .WithSummary("Контент-система ленты: все материалы");
        backoffice.MapPut("/feed/articles/{id}", async (string id, FeedArticleRequest r, ClaimsPrincipal user, FeedContentService s, CancellationToken ct) =>
                await s.SaveAsync(new FeedArticle(id, r.Kind, r.Title ?? "", r.Body ?? "", r.Source ?? "", r.Targeting ?? new FeedTargeting(), r.Active, r.Priority, default, null), BackofficeAuth.Actor(user), ct))
            .WithTags("Лента").Problems(401, 403, 422)
            .WithSummary("Создать или изменить материал ленты");
        backoffice.MapPost("/feed/articles/{id}/active", async (string id, FeedActiveRequest r, ClaimsPrincipal user, FeedContentService s, CancellationToken ct) =>
                await s.SetActiveAsync(id, r.Active, BackofficeAuth.Actor(user), ct))
            .WithTags("Лента").Problems(401, 403, 404)
            .WithSummary("Включить или выключить материал ленты");

        var ai = api.MapGroup("").WithTags("ИИ");
        ai.MapGet("/ai/status", async (ILlmClient llm, CancellationToken ct) =>
            {
                var available = await llm.IsAvailableAsync(ct);
                return new AiStatusDto(available, llm.Model, available ? "llm" : "rules");
            })
            .WithSummary("Доступна ли локальная LLM (иначе ассистент работает в режиме правил)");
        companies.MapPost("/assistant", (string inn, AssistantRequest r, CreditAssistant assistant, CancellationToken ct) =>
                assistant.AskAsync(inn, r.Message ?? "", r.History ?? [], ct))
            .RequireRateLimiting("assistant")
            .WithTags("ИИ")
            .Problems(404, 429)
            .WithSummary("Кредитный ассистент: LLM с инструментами (прогноз, симулятор, заявки, черновик). Ничего не отправляет сам");
        ai.MapGet("/backoffice/applications/{id:guid}/copilot", async (Guid id, LoanApplicationService s, UnderwriterCopilot copilot, CancellationToken ct) =>
                await copilot.SummarizeAsync(await s.GetAsync(id, ct), ct))
            .RequireAuthorization(BackofficeAuth.Policy)
            .Problems(401, 403, 404)
            .WithSummary("Сводка рисков для андеррайтера. Решение остаётся за человеком");

        api.MapPost("/demo/reset", async (IConfiguration config, AppDbContext db, LoanApplicationService s, CancellationToken ct) =>
            {
                // Только для демо-стенда: на проде выключается Demo:AllowReset=false
                if (!config.GetValue("Demo:AllowReset", false)) return Results.NotFound();
                await db.Outbox.ExecuteDeleteAsync(ct);
                await db.DocumentContents.ExecuteDeleteAsync(ct);
                await db.FeedEvents.ExecuteDeleteAsync(ct);
                await db.Applications.ExecuteDeleteAsync(ct);
                await DemoSeeder.SeedFactoryAsync(s, ct);
                return Results.NoContent();
            })
            .WithTags("Демо").WithSummary("Сбросить демо-данные и положить заявку завода в очередь");

        api.MapPost("/demo/faults", async (FaultRequest r, IHttpClientFactory http, IConfiguration config, CancellationToken ct) =>
            {
                // Прокси к mock-external: переключатель «БКИ недоступно» из демо-панели. Только на демо-стенде, как и сброс
                if (!config.GetValue("Demo:AllowReset", false)) return Results.NotFound();
                if (!DemoFaultSources.Contains(r.Source) || !DemoFaultModes.Contains(r.Mode))
                    return Results.Problem("Источник: bki|egrul|pb|girbo|rko|rmsp, режим: ok|down|slow", statusCode: StatusCodes.Status400BadRequest);
                var client = http.CreateClient();
                var baseUrl = (config["External:BaseUrl"] ?? "http://localhost:5080/").TrimEnd('/');
                using var response = await client.PostAsJsonAsync($"{baseUrl}/admin/faults", r, ct);
                return Results.Content(await response.Content.ReadAsStringAsync(ct), "application/json", statusCode: (int)response.StatusCode);
            })
            .WithTags("Демо").WithSummary("Имитация сбоя внешнего источника (source: bki|egrul|pb|girbo|rko|rmsp; mode: ok|down|slow)");

        api.MapGet("/demo/statement/{inn}", async (string inn, ClaimsPrincipal user, IHttpClientFactory http, IConfiguration config, CancellationToken ct) =>
            {
                // Демо: выписка «из другого банка» в формате 1С, чтобы пройти сценарий клиента без своего файла
                if (!config.GetValue("Demo:AllowReset", false) || !BackofficeAuth.Owns(user, inn)) return Results.NotFound();
                var client = http.CreateClient();
                var baseUrl = (config["External:BaseUrl"] ?? "http://localhost:5080/").TrimEnd('/');
                using var response = await client.GetAsync($"{baseUrl}/rko/{Uri.EscapeDataString(inn)}/statement-1c", ct);
                if (!response.IsSuccessStatusCode) return Results.NotFound();
                return Results.Text(await response.Content.ReadAsStringAsync(ct), "text/plain; charset=utf-8");
            })
            .RequireAuthorization(BackofficeAuth.ClientPolicy)
            .WithTags("Демо").WithSummary("Демо-выписка компании в формате 1CClientBankExchange за 6 месяцев (как выгрузка из интернет-банка)");
    }

    private static readonly HashSet<string> DemoFaultSources = new(StringComparer.OrdinalIgnoreCase) { "bki", "egrul", "pb", "girbo", "rko", "rmsp" };
    private static readonly HashSet<string> DemoFaultModes = new(StringComparer.OrdinalIgnoreCase) { "ok", "down", "slow" };

    /// <summary>Коды ошибок в OpenAPI: все ответы с ошибкой — RFC 9457 problem+json.</summary>
    private static RouteHandlerBuilder Problems(this RouteHandlerBuilder builder, params int[] codes)
    {
        foreach (var code in codes) builder.ProducesProblem(code);
        return builder;
    }

    /// <summary>Enum из query/формы: принимаем и "MANUAL_REVIEW" (как в JSON), и "ManualReview".</summary>
    private static T? ParseEnum<T>(string? value) where T : struct, Enum =>
        Enum.TryParse<T>(value?.Replace("_", ""), ignoreCase: true, out var parsed) ? parsed : null;

    private static string? Limit(string? value, int max) => value is null ? null : value.Length > max ? value[..max] : value;
}
