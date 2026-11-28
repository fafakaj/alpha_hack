using System.Security.Cryptography;
using System.Text.Json;
using AlfaVovremya.Application;
using AlfaVovremya.Application.Collection;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AlfaVovremya.Api;

internal sealed record CollectionActor(string Id, bool IsAgent = false, bool IsSystem = false)
{
    public string Key => (IsSystem ? "system/" : IsAgent ? "agent/" : "client/") + Id;
}

internal sealed partial class CollectionStore(AppDbContext db, TimeProvider clock, IConfiguration config, IBorrowerDataGateway registration)
{
    internal const MandateRights Rights = MandateRights.ViewApplications | MandateRights.PrepareApplications;
    internal bool Enabled => config.GetValue("Collection:Enabled", false);
    internal bool AutoQuestions => Enabled && config.GetValue("Collection:AutoQuestions", true);
    internal bool PermitsExternalTerms(string inn) => Enabled && config.GetValue("Demo:Enabled", false)
        && (config["Collection:SyntheticCompanies"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains(inn, StringComparer.Ordinal);
    internal static NotFoundException Missing() => new("Досье или источник недоступны");
    private static CollectionDossier Decode(CollectionRevision row) => JsonSerializer.Deserialize<CollectionDossier>(row.Snapshot)!;
    private IQueryable<CollectionRevision> Rows => db.Set<CollectionRevision>().AsNoTracking();
    private IQueryable<CollectionRevision> Current => Rows.Where(r => !db.Set<CollectionRevision>()
        .Any(next => next.DossierId == r.DossierId && next.Revision > r.Revision));
    private IQueryable<CollectionRevision> Visible(CollectionActor actor)
    {
        if (!actor.IsAgent) return Current.Where(r => r.CompanyInn == actor.Id);
        var now = clock.GetUtcNow();
        return Current.Where(r => r.AgentId == actor.Id &&
            (r.Status == "queued" || r.Status == "accepted" || r.Status == "returned") &&
            db.AgentMandates.Any(m => m.Id == r.MandateId && m.CompanyInn == r.CompanyInn && m.AgentId == actor.Id &&
                m.Status == MandateStatus.Active && m.ValidUntil > now && (m.Rights & Rights) == Rights));
    }

    internal async Task<CollectionCard[]> ListAsync(CollectionActor actor, CancellationToken ct)
    {
        var query = Visible(actor);
        if (actor.IsAgent) query = query.Where(r => r.Status == "queued");
        var rows = await query.OrderByDescending(r => r.At).ThenBy(r => r.DossierId).ToListAsync(ct);
        return rows.Select(r => Decode(r).Card()).ToArray();
    }

    internal async Task<CollectionDossier> ReadAsync(CollectionActor actor, Guid id, CancellationToken ct) =>
        Decode(await Visible(actor).SingleOrDefaultAsync(r => r.DossierId == id, ct) ?? throw Missing());

    // A mandate row lock serializes its commands with rights changes on PostgreSQL.
    // For object state the conditional PUT serializes the entire operation, including authorization.
    private async Task<AgentMandate> MandateAsync(Guid id, string inn, bool requireActive, CancellationToken ct)
    {
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM agent_mandates WHERE \"Id\" = {id} AND \"CompanyInn\" = {inn} FOR UPDATE", ct);
        var mandate = await db.AgentMandates.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id && m.CompanyInn == inn, ct);
        if (mandate is null || requireActive && !mandate.Allows(Rights, clock.GetUtcNow())) throw Missing();
        return mandate;
    }

    internal async Task<CollectionDossier> CreateAsync(CollectionActor actor, Guid mandateId, string key,
        IBorrowerDataGateway gateway, CancellationToken ct)
    {
        if (!Enabled) throw new DomainException("Учебный сбор выключен");
        _ = new Inn(actor.Id);
        var fingerprint = Hash(new { command = "create", mandateId });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var mandate = await MandateAsync(mandateId, actor.Id, true, ct);
        if (await ReplayAsync(actor, key, fingerprint, ct) is { } prior) return prior;
        var now = clock.GetUtcNow();
        var d = new CollectionDossier { Id = Guid.NewGuid(), CompanyInn = actor.Id, MandateId = mandateId,
            AgentId = mandate.AgentId, Version = 1, CollectionYear = now.ToOffset(TimeSpan.FromHours(3)).Year };
        var synthetic = await RefreshRegistrationAsync(d, gateway, now, ct);
        var knownFixture = config.GetValue("Demo:Enabled", false) &&
            config.GetSection("Collection:DemoCompanies").GetChildren().Any(c => c.Value == actor.Id);
        if (!synthetic && !(d.RegistryStatus == "unavailable" && knownFixture))
        {
            var demos = await gateway.ListDemoCompaniesAsync(ct);
            // The test stand clones a named registry template through its staff-only /demo/companies route.
            // Clones retain the template name with this suffix and are absent from the public persona list.
            var fixture = config.GetValue("Demo:AllowReset", false) && config.GetValue("Demo:Enabled", false) &&
                demos.Any(c => d.Registry?.Name == $"{c.Name} (тест {actor.Id[^4..]})");
            if (!fixture && !demos.Any(c => c.Inn == actor.Id))
                throw new DomainException("Учебный сбор доступен для демо-компаний");
        }
        d.Evaluate(now, false);
        d.Changes.Add("Открыт учебный сбор на покупку станка");
        await SaveAsync(d, actor, key, fingerprint, ct);
        await tx.CommitAsync(ct);
        return d;
    }

    private static async Task<bool> RefreshRegistrationAsync(CollectionDossier d, IBorrowerDataGateway source, DateTimeOffset now, CancellationToken ct)
    {
        d.Registry = null;
        try
        {
            var r = await source.FindRegistrationAsync(d.CompanyInn, ct);
            if (r == null || r.Inn != d.CompanyInn) { d.RegistryStatus = "notFound"; return false; }
            d.Registry = new(r.Inn, r.Name, r.Form, r.Ogrn, r.Okved, "Демо-ЕГРЮЛ", "У-01/2026", now);
            d.RegistryStatus = "found";
            return r.Synthetic;
        }
        catch (ExternalSourceUnavailableException) { d.RegistryStatus = "unavailable"; return false; }
    }

    internal async Task<CollectionDossier> ChangeAsync(CollectionActor actor, Guid id, int version, string key,
        string command, object payload, Func<CollectionDossier, Task> apply, CancellationToken ct, bool externalPermission = false, string? receiptHash = null)
    {
        if (!Enabled && command != "withdraw") throw new DomainException("Учебный сбор выключен");
        var fingerprint = Hash(new { id, version, command, payload });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var owned = Rows.Where(r => r.DossierId == id);
        owned = actor.IsAgent ? owned.Where(r => r.AgentId == actor.Id) : owned.Where(r => r.CompanyInn == actor.Id);
        var owner = await owned.Where(r => r.Revision == 1).Select(r => new { r.MandateId, r.CompanyInn }).SingleOrDefaultAsync(ct)
            ?? throw Missing();
        var requiresActive = actor.IsAgent || actor.IsSystem || externalPermission || command == "confirm";
        var mandate = await MandateAsync(owner.MandateId, owner.CompanyInn, requiresActive, ct);
        var row = await owned.OrderByDescending(r => r.Revision).FirstAsync(ct);
        var dossier = Decode(row);
        if (actor.IsAgent && row.Status is not ("queued" or "returned" or "accepted"))
        {
            var previous = await owned.Where(r => r.Revision >= version && r.Status == "queued").ToListAsync(ct);
            if (previous.Any(r => Decode(r).Version == version)) throw Stale();
            throw Missing();
        }
        if (await ReplayAsync(actor, key, fingerprint, ct) is { } prior)
        {
            if (prior.Version != dossier.Version)
            {
                // A receipt cannot disclose a superseded original or an earlier agent handoff.
                var active = Decode(row).Files.Where(f => f.Active).Select(f => f.Document.SourceId).ToHashSet();
                if (actor.IsAgent || prior.Files.Any(f => f.Active && !active.Contains(f.Document.SourceId))) throw Stale();
            }
            return prior;
        }
        if (version != dossier.Version) throw Stale();
        var sequence = checked(row.Revision + 1);
        if (receiptHash != null && dossier.Files.Any(f => f.Active && f.Hash == receiptHash))
        {
            await SaveAsync(dossier, actor, key, fingerprint, ct, sequence);
            await tx.CommitAsync(ct);
            return dossier;
        }
        if ((dossier.Status is "accepted" or "acceptedWithdrawn") && command is "message" or "remove") throw Stale();
        dossier.Version++;
        // The agent sees the client's changes on the confirmed snapshot.
        if (command != "confirm") dossier.Changes = [];
        if (command == "message" && dossier.RegistryStatus != "found")
            await RefreshRegistrationAsync(dossier, registration, clock.GetUtcNow(), ct);
        await apply(dossier);
        if (command is "message" or "remove") dossier.ChangesAfterReturn?.AddRange(dossier.Changes);
        if (requiresActive && !mandate.Allows(Rights, clock.GetUtcNow())) throw Missing();
        await SaveAsync(dossier, actor, key, fingerprint, ct, sequence);
        await tx.CommitAsync(ct);
        return dossier;
    }

    internal IQueryable<CollectionRevision> Due(DateTimeOffset now) =>
        Current.Where(r => r.Status == "collecting" && r.ReminderAt != null && r.ReminderAt <= now &&
            db.AgentMandates.Any(m => m.Id == r.MandateId && m.Status == MandateStatus.Active && m.ValidUntil > now &&
                (m.Rights & Rights) == Rights));
    internal static StaleVersionException Stale() => new("Досье изменилось. Обновите карточку");

    private async Task<CollectionDossier?> ReplayAsync(CollectionActor actor, string key, string fingerprint, CancellationToken ct)
    {
        var row = await Rows.SingleOrDefaultAsync(r => r.Actor == actor.Key && r.OperationKey == key, ct);
        if (row == null) return null;
        if (row.Fingerprint != fingerprint) throw new StaleVersionException("Ключ уже использован для другой команды");
        return Decode(row);
    }

    private async Task SaveAsync(CollectionDossier d, CollectionActor actor, string key, string fingerprint, CancellationToken ct, int? sequence = null)
    {
        var due = d.PromiseContractOn;
        DateTimeOffset? reminder = d.Status == "collecting" && !d.ReminderDelivered &&
            !d.Files.Any(f => f.Active && f.ForRole("contract")?.Document.Status == "complete") && due != null
            ? new DateTimeOffset(due.Value.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(3)).ToUniversalTime() : null;
        db.Add(new CollectionRevision { DossierId = d.Id, Revision = sequence ?? d.Version, CompanyInn = d.CompanyInn,
            MandateId = d.MandateId, AgentId = d.AgentId, Actor = actor.Key, Status = d.Status, Fingerprint = fingerprint,
            OperationKey = key, Snapshot = JsonSerializer.Serialize(d), At = clock.GetUtcNow(), ReminderAt = reminder });
        await db.SaveChangesAsync(ct);
    }

    internal static string Hash(object data) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));

    // A lost race needs a fresh snapshot to distinguish an identical retry from a stale edit.
    internal static async Task<T> WriteAsync<T>(IServiceScopeFactory scopes, Func<IServiceProvider, Task<T>> run, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await using var scope = scopes.CreateAsyncScope();
            try { return await run(scope.ServiceProvider); }
            catch (Exception e) when (attempt < 5 && (e is DbUpdateConcurrencyException ||
                e is DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } }))
            {
                await Endpoints.WaitForWriterAsync(attempt, ct);
            }
        }
    }
}
