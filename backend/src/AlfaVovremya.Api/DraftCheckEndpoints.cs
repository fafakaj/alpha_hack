using AlfaVovremya.Application;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;

namespace AlfaVovremya.Api;

public static class DraftCheckEndpoints
{
    public static void MapDraftChecks(this RouteGroupBuilder agent)
    {
        var checks = agent.MapGroup("/clients/{inn}/applications/{id:guid}/checks");
        checks.MapGet("", async (string inn, Guid id, HttpContext http, AgentDraftService drafts, IDraftCheckStore store, CancellationToken ct) =>
        {
            var draft = await drafts.GetAsync(AgentAuth.Current(http), inn, id, ct);
            return await store.ReadAsync(draft, ct);
        }).WithSummary("Проверки текущей редакции черновика");

        checks.MapPost("/retry", async (string inn, Guid id, HttpContext http, AgentDraftService drafts, IDraftCheckStore store, CancellationToken ct) =>
        {
            var draft = await drafts.GetAsync(AgentAuth.Current(http), inn, id, ct, MandateRights.PrepareApplications);
            return await store.RetryAsync(draft, ct);
        }).Problems(409, 422).WithSummary("Повторить проверки черновика с замечаниями");
    }

    public static void MapClientDraftChecks(this RouteGroupBuilder api)
    {
        api.MapGet("/companies/{inn}/applications/{id:guid}/draft-checks", async (
            string inn, Guid id, LoanApplicationService loans, IDraftCheckStore store, CancellationToken ct) =>
        {
            var draft = await loans.GetOwnedAsync(inn, id, ct);
            if (draft.Channel != ApplicationChannel.Agent) throw new NotFoundException("Заявка агента не найдена");
            var checks = await store.ReadAsync(draft, ct);
            var completed = DraftGates.Types.Keys.All(code => checks.Items.Any(c => c.Gate == code && !c.IsStale && !c.RetryPending &&
                c.Status is CheckStatus.Passed or CheckStatus.Warning or CheckStatus.Failed));
            var summary = !completed ? "Для этой редакции нет завершённой проверки"
                : checks.Items.Any(c => c.Status == CheckStatus.Failed)
                    ? "Часть источников не ответила. Агент подтвердил отправку с предупреждениями"
                    : "Проверены комплектность, условия и дубли заявки";
            return new ClientDraftCheckSummary(draft.DraftRevision, summary);
        }).RequiresClient().RequireRateLimiting("client").WithTags("Агенты клиента").Problems(404, 429)
            .WithSummary("Итог предпроверок агентской заявки для клиента");
    }
}

public sealed record ClientDraftCheckSummary(int Revision, string Summary);
