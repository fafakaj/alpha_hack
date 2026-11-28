using AlfaVovremya.Application;
using AlfaVovremya.Application.Collection;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Api;

internal static class CollectionEndpoints
{
    internal sealed record Start(Guid MandateId);
    internal sealed record Confirm(int Version, bool ShareWithAgent);
    internal sealed record Versioned(int Version);
    internal sealed record Decide(int Version, string? Decision, string? Question, string? Field = null);

    internal static void MapCollection(this RouteGroupBuilder api, HostSurfaces surfaces)
    {
        if (surfaces.Client)
        {
            var client = api.MapGroup("/companies/{inn}/collection").WithTags("Учебный сбор")
                .RequireAuthorization(ClientAuth.Policy).RequireRateLimiting("client").AddEndpointFilter(NoCache);
            client.MapGet("", (string inn, CollectionStore s, CancellationToken ct) => s.ListAsync(new(inn), ct));
            client.MapGet("/{id:guid}", async (string inn, Guid id, CollectionStore s, CancellationToken ct) =>
                (await s.ReadAsync(new(inn), id, ct)).Card());
            client.MapPost("", (string inn, Start body, HttpContext h, IServiceScopeFactory scopes, CancellationToken ct) =>
                Run(scopes, (s, sp) => s.CreateAsync(new(inn), body.MandateId, Key(h),
                    sp.GetRequiredService<IBorrowerDataGateway>(), ct), ct));
            client.MapPost("/{id:guid}/messages", async (string inn, Guid id, HttpContext h, CollectionStore read,
                IServiceScopeFactory scopes, CancellationToken ct) =>
            {
                var key = Key(h);
                if (!read.Enabled) throw new DomainException("Учебный сбор выключен");
                await read.ReadAsync(new(inn), id, ct);
                var message = await CollectionStore.ReadSubmissionAsync(inn, h, scopes, ct);
                Task<CollectionCard> Apply() => Run(scopes, (s, sp) => s.ChangeAsync(new(inn), id, message.Version, key, "message",
                    message.Fingerprint, d => sp.GetRequiredService<CollectionCommands>().MessageAsync(d, message, key, ct),
                    ct, externalPermission: message.AllowExternalTerm,
                    receiptHash: message.Input == new CollectionInput(null, null, null, null, null) ? message.Upload?.Hash : null), ct);
                if (message.Upload == null) return await Apply();
                var lease = Guid.NewGuid();
                if (!await CollectionStore.ParseLeaseAsync(scopes, id, lease, false, ct))
                {
                    h.Response.Headers.RetryAfter = "2";
                    throw new BadHttpRequestException("Досье уже разбирает вложение. Повторите запрос.", 429);
                }
                try { return await Apply(); }
                finally
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await CollectionStore.ParseLeaseAsync(scopes, id, lease, true, cleanup.Token);
                }
            }).Accepts<IFormFile>("multipart/form-data", "application/x-www-form-urlencoded");
            client.MapPost("/{id:guid}/confirm", (string inn, Guid id, Confirm body, HttpContext h, IServiceScopeFactory scopes, TimeProvider clock, CancellationToken ct) =>
                Run(scopes, (s, _) => s.ChangeAsync(new(inn), id, body.Version, Key(h), "confirm", body, d =>
                {
                    CollectionCommands.Confirm(d, body.ShareWithAgent, clock.GetUtcNow());
                    return Task.CompletedTask;
                }, ct), ct));
            client.MapPost("/{id:guid}/withdraw", (string inn, Guid id, Versioned body, HttpContext h, IServiceScopeFactory scopes, TimeProvider clock, CancellationToken ct) =>
                Run(scopes, (s, _) => s.ChangeAsync(new(inn), id, body.Version, Key(h), "withdraw", body, d =>
                {
                    if (d.Status is "accepted" or "acceptedWithdrawn")
                    {
                        d.Status = "acceptedWithdrawn";
                        d.Shared = false;
                    }
                    else d.Evaluate(clock.GetUtcNow(), false);
                    d.Changes.Add("Клиент отозвал согласие на передачу досье");
                    return Task.CompletedTask;
                }, ct), ct));
            client.MapPost("/{id:guid}/sources/{sourceId:guid}/remove", (string inn, Guid id, Guid sourceId, Versioned body,
                HttpContext h, IServiceScopeFactory scopes, TimeProvider clock, CancellationToken ct) =>
                Run(scopes, (s, _) => s.ChangeAsync(new(inn), id, body.Version, Key(h), "remove", new { sourceId }, d =>
                {
                    var file = d.Files.SingleOrDefault(f => f.Document.SourceId == sourceId && f.Active) ?? throw CollectionStore.Missing();
                    file.Active = false;
                    d.Changes.Add("Удалён файл: " + file.Document.Name);
                    d.Evaluate(clock.GetUtcNow(), s.AutoQuestions);
                    return Task.CompletedTask;
                }, ct), ct));
            client.MapGet("/{id:guid}/sources/{sourceId:guid}", (string inn, Guid id, Guid sourceId,
                CollectionStore s, IDocumentStore files, IServiceScopeFactory scopes, CancellationToken ct) => SourceAsync(new(inn), id, sourceId, s, files, scopes, ct));
        }
        if (surfaces.Agent)
        {
            var agent = api.MapGroup("/agent/collection").WithTags("Учебный сбор агента")
                .RequireAuthorization(AgentAuth.Policy).RequireRateLimiting("reads")
                .AddEndpointFilter(AgentAuth.RequireActive).AddEndpointFilter(NoCache);
            agent.MapGet("", (HttpContext h, CollectionStore s, CancellationToken ct) => s.ListAsync(Agent(h), ct));
            agent.MapGet("/{id:guid}", async (Guid id, HttpContext h, CollectionStore s, CancellationToken ct) =>
                (await s.ReadAsync(Agent(h), id, ct)).Card());
            agent.MapGet("/{id:guid}/sources/{sourceId:guid}", (Guid id, Guid sourceId, HttpContext h,
                CollectionStore s, IDocumentStore files, IServiceScopeFactory scopes, CancellationToken ct) => SourceAsync(Agent(h), id, sourceId, s, files, scopes, ct));
            agent.MapPost("/{id:guid}/decisions", (Guid id, Decide body, HttpContext h, IServiceScopeFactory scopes, TimeProvider clock, CancellationToken ct) =>
                Run(scopes, (s, _) => s.ChangeAsync(Agent(h), id, body.Version, Key(h), "decide", body, d =>
                {
                    CollectionCommands.Decision(d, body.Decision, body.Question, clock.GetUtcNow(), body.Field);
                    return Task.CompletedTask;
                }, ct), ct));
        }
    }

    private static CollectionActor Agent(HttpContext http) => new(AgentAuth.Current(http).Id, true);
    private static string Key(HttpContext http)
    {
        var header = http.Request.Headers["Idempotency-Key"];
        if (header.Count != 1 || header[0] is not { Length: > 0 and <= 100 } key ||
            string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl))
            throw new DomainException("Укажите Idempotency-Key до 100 знаков");
        return key;
    }

    private static async Task<CollectionCard> Run(IServiceScopeFactory scopes, Func<CollectionStore, IServiceProvider, Task<CollectionDossier>> action,
        CancellationToken ct) => (await CollectionStore.WriteAsync(scopes, sp => action(sp.GetRequiredService<CollectionStore>(), sp), ct)).Card();

    private static async Task<IResult> SourceAsync(CollectionActor actor, Guid id, Guid sourceId, CollectionStore s,
        IDocumentStore files, IServiceScopeFactory scopes, CancellationToken ct)
    {
        var d = await s.ReadAsync(actor, id, ct);
        var file = d.Files.SingleOrDefault(f => f.Active && f.Document.SourceId == sourceId) ?? throw CollectionStore.Missing();
        var stream = await files.OpenAsync(sourceId, ct) ?? throw CollectionStore.Missing();
        try
        {
            // S3 may take time to copy the original. Check the latest committed rights and source again before disclosure.
            await using var scope = scopes.CreateAsyncScope();
            var latest = await scope.ServiceProvider.GetRequiredService<CollectionStore>().ReadAsync(actor, id, ct);
            if (!latest.Files.Any(f => f.Active && f.Document.SourceId == sourceId)) throw CollectionStore.Missing();
            return Results.Stream(stream, "application/octet-stream", file.Document.Name);
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    private static ValueTask<object?> NoCache(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        ctx.HttpContext.Response.Headers.CacheControl = "private, no-store";
        ctx.HttpContext.Response.Headers.XContentTypeOptions = "nosniff";
        return next(ctx);
    }
}
