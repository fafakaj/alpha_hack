using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Infrastructure.Pipeline;

/// <summary>Воспроизводит действия демо-агента до начала показа, в том числе на стенде без фонового worker.</summary>
public sealed class DemoDraftChecks(AppDbContext db, IServiceProvider services)
{
    public async Task CompleteAsync(LoanApplication draft, CancellationToken ct)
    {
        var ids = await db.DraftChecks.AsNoTracking()
            .Where(c => c.ApplicationId == draft.Id && c.Revision == draft.DraftRevision)
            .Select(c => c.Id).ToArrayAsync(ct);
        if (ids.Length == 0) throw new InvalidOperationException("Для демо-черновика не созданы предпроверки");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        using var worker = ActivatorUtilities.CreateInstance<OutboxWorker>(services);
        while (true)
        {
            // Each pass observes the work just committed by independent worker scopes.
            services.GetService<S3StateSession>()?.BeginNextOperation(db);
            if (!await db.DraftChecks.AsNoTracking().AnyAsync(c => ids.Contains(c.Id) &&
                    (c.Status == CheckStatus.Queued || c.Status == CheckStatus.Running), token)) return;
            if (await worker.ProcessBatchAsync(token, OutboxKind.DraftCheck, ids, concurrency: 1) == 0)
                await Task.Delay(100, token);
        }
    }
}
