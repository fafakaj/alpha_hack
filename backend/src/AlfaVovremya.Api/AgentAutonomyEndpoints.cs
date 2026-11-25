using System.Text.Json.Serialization;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Domain.Products;
using AiAction = AlfaVovremya.Domain.Autonomy.AiAction;
using AiActionStatus = AlfaVovremya.Domain.Autonomy.AiActionStatus;

namespace AlfaVovremya.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProposeDraftRequest(string Text);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProposeAssistanceRequest(string Tool);

public sealed record AgentProposalDto(Guid Id, string Tool, int Level, ProductCode Product, decimal Amount,
    int TermMonths, string Purpose, string Explanation, string ModelVersion, string Request,
    Guid? ApplicationId, DateTimeOffset ProposedAt, DateTimeOffset? ConfirmedAt, string? ConfirmedBy,
    DateTimeOffset? UndoneAt, string? Result, AiActionStatus Status)
{
    internal static AgentProposalDto From(AiAction a)
    {
        var input = ProposalInput.Read(a);
        var tool = AgentAutonomyService.PublicTool(a.Tool);
        var result = a.Status switch
        {
            AiActionStatus.RolledBack => "Созданный черновик отменён агентом",
            AiActionStatus.Rejected => "Агент отклонил предложение",
            AiActionStatus.Confirmed when tool == AutonomyPolicy.CreateDraft => "Создан черновик",
            AiActionStatus.Confirmed when tool == AutonomyPolicy.RetryChecks => "Повторные проверки поставлены в очередь",
            AiActionStatus.Confirmed when tool == AutonomyPolicy.RequestDocument => "Клиенту отправлено уведомление о запрошенном документе",
            _ => null,
        };
        return new(a.Id, tool, a.Level, input.Product, input.Amount, input.TermMonths, input.Purpose ?? "",
            input.Explanation ?? a.Request, a.Model ?? "rules", a.Request, a.ResultId ?? input.ApplicationId, a.At,
            a.ConfirmedAt, a.ConfirmedAt.HasValue ? a.DecidedBy : null, a.UndoneAt, result, a.Status);
    }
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
        client.MapPost("/proposals/{id:guid}/reject", async (HttpContext http, string inn, Guid id, AgentAutonomyService service, CancellationToken ct) =>
            AgentProposalDto.From(await service.RejectAsync(AgentAuth.Current(http), inn, id, ct)))
            .WithSummary("Отклонить предложение агента");
    }
}
