using System.Text.Json.Serialization;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Infrastructure.Persistence;

namespace AlfaVovremya.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProposeDraftRequest(string Text);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProposeAssistanceRequest(string Tool);

public sealed record AgentProposalDto(Guid Id, string Tool, int Level, ProductCode Product, decimal Amount,
    int TermMonths, string Purpose, string Explanation, string ModelVersion, string Request,
    Guid? ApplicationId, DateTimeOffset ProposedAt, DateTimeOffset? ConfirmedAt, string? ConfirmedBy,
    DateTimeOffset? UndoneAt, string? Result)
{
    internal static AgentProposalDto From(AgentAiAction a) =>
        new(a.Id, a.Tool, a.Level, a.Product, a.Amount, a.TermMonths, a.Purpose, a.Explanation, a.ModelVersion,
            a.Request, a.ApplicationId, a.ProposedAt, a.ConfirmedAt, a.ConfirmedBy, a.UndoneAt, a.Result);
}

public static class AgentAutonomyEndpoints
{
    public static void MapAgentAutonomy(this RouteGroupBuilder agent)
    {
        var client = agent.MapGroup("/clients/{inn}");
        client.MapPost("/proposals", async (HttpContext http, string inn, ProposeDraftRequest request, AgentAutonomyService service, CancellationToken ct) =>
            AgentProposalDto.From(await service.ProposeDraftAsync(AgentAuth.Current(http), inn, request.Text, ct)))
            .RequireRateLimiting("assistant").WithSummary("Подобрать и сохранить предложение условий для подтверждения агентом");
        client.MapPost("/applications/{applicationId:guid}/proposals", async (HttpContext http, string inn, Guid applicationId, ProposeAssistanceRequest request, AgentAutonomyService service, CancellationToken ct) =>
            AgentProposalDto.From(await service.ProposeAssistanceAsync(AgentAuth.Current(http), inn, applicationId, request.Tool, ct)))
            .WithSummary("Подготовить повтор проверки или напоминание клиенту о документе");
        client.MapGet("/proposals", async (HttpContext http, string inn, AgentAutonomyService service, CancellationToken ct) =>
            (await service.ListAsync(AgentAuth.Current(http), inn, ct)).Select(AgentProposalDto.From))
            .WithSummary("Журнал предложений и решений агента по этому клиенту");
        client.MapPost("/proposals/{id:guid}/confirm", async (HttpContext http, string inn, Guid id, AgentAutonomyService service, CancellationToken ct) =>
            ApplicationDto.ForAgent(await service.ConfirmAsync(AgentAuth.Current(http), inn, id, ct)))
            .WithSummary("Выполнить сохранённое предложение после подтверждения агента");
        client.MapPost("/proposals/{id:guid}/undo", async (HttpContext http, string inn, Guid id, AgentAutonomyService service, CancellationToken ct) =>
            ApplicationDto.ForAgent(await service.UndoAsync(AgentAuth.Current(http), inn, id, ct)))
            .WithSummary("Отменить созданный ИИ черновик до первой отправки клиенту");
    }
}
