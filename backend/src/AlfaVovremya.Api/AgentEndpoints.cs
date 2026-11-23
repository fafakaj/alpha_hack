namespace AlfaVovremya.Api;

/// <summary>
/// ЗАГЛУШКА задачи A5 (API агента): маршруты зарезервированы и закрыты политикой <see cref="AgentAuth.Policy"/>,
/// вместо логики — 501. В OpenAPI не публикуются, пока не готовы. Логика под ними уже есть:
///
///   mandates                                → AgentMandateService.RequestAsync / ListByAgentAsync
///   clients/{inn}/applications (POST)       → AgentDraftService.CreateAsync
///   clients/{inn}/applications/{id}         → AgentDraftService.GetAsync / UpdateAsync
///   …/send, …/cancel, …/documents           → AgentDraftService.SendAsync / DeleteAsync / UploadDocumentAsync
///   applications, tasks, commissions        → AgentDraftService.ListAsync / TasksAsync / CommissionsAsync
///   …/hint                                  → AgentCopilot.HintAsync (подсказка, что подготовить)
///   notifications                           → NotificationService с Recipient.Agent(agentId)
///   recommendations, simulations            → ProductRecommender / CompanyInsightsService после AgentMandateService.EnsureAsync
///
/// Ответы агенту — ApplicationDto.ForAgent: без PD, балла и грейда, без разбора выписки; скачивания документов нет. Для PUT добавить метод в CORS (Program.cs).
/// </summary>
public static class AgentEndpoints
{
    public static void MapAgentApi(this RouteGroupBuilder api)
    {
        var agent = api.MapGroup("/agent").WithTags("Агент").RequireAuthorization(AgentAuth.Policy).RequireRateLimiting("reads").ExcludeFromDescription();

        agent.MapPost("/login", NotReady).AllowAnonymous().RequireRateLimiting("login");
        agent.MapGet("/me", NotReady);
        agent.MapGet("/tasks", NotReady);
        agent.MapGet("/clients", NotReady);
        agent.MapPost("/mandates", NotReady);
        agent.MapGet("/applications", NotReady);
        agent.MapGet("/commissions", NotReady);
        agent.MapGet("/notifications", NotReady);

        var client = agent.MapGroup("/clients/{inn}");
        client.MapPost("/recommendations", NotReady);
        client.MapPost("/simulations", NotReady);
        client.MapPost("/applications", NotReady);
        client.MapGet("/applications/{id:guid}", NotReady);
        client.MapPut("/applications/{id:guid}", NotReady);
        client.MapGet("/applications/{id:guid}/hint", NotReady);
        client.MapPost("/applications/{id:guid}/send", NotReady);
        client.MapPost("/applications/{id:guid}/documents", NotReady);
        client.MapPost("/applications/{id:guid}/cancel", NotReady);
    }

    private static IResult NotReady() =>
        Results.Problem("Кабинет агента ещё не готов", title: "Не реализовано", statusCode: StatusCodes.Status501NotImplemented);
}
