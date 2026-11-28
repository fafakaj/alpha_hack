using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Infrastructure.Persistence;

public sealed class DraftCheckStore(AppDbContext db, TimeProvider clock) : IDraftCheckStore
{
    public static void Configure(ModelBuilder builder)
    {
        var check = builder.Entity<DraftCheck>();
        check.ToTable("draft_checks");
        check.HasKey(c => c.Id);
        check.Property(c => c.Id).ValueGeneratedNever();
        check.HasIndex(c => new { c.ApplicationId, c.Revision, c.Gate }).IsUnique();
        check.Property(c => c.Gate).HasMaxLength(24);
        check.Property(c => c.Status).HasConversion<string>().HasMaxLength(20);
        check.Property(c => c.Version).IsRowVersion();
        check.HasOne<LoanApplication>().WithMany().HasForeignKey(c => c.ApplicationId).OnDelete(DeleteBehavior.Cascade);
    }

    public static async Task<List<(Guid Id, int Revision)>> TrackDraftsAsync(AppDbContext db, List<OutboxMessage> work, CancellationToken ct)
    {
        var changed = db.ChangeTracker.Entries<LoanApplication>()
            .Where(e => e.Entity.Status == ApplicationStatus.Draft &&
                (e.State == EntityState.Added || e.Property(a => a.DraftRevision).IsModified))
            .ToList();
        foreach (var entry in changed)
        {
            var draft = entry.Entity;
            foreach (var gate in DraftGates.For(draft.Channel))
            {
                var row = new DraftCheck { ApplicationId = draft.Id, Revision = draft.DraftRevision, Gate = gate };
                db.DraftChecks.Add(row);
                work.Add(new OutboxMessage { Kind = OutboxKind.DraftCheck, SubjectId = row.Id });
            }
        }

        var grants = db.ChangeTracker.Entries<AgentMandate>()
            .Where(e => e.Entity.DomainEvents.OfType<MandateChanged>().Any(m => m.Status == MandateStatus.Active &&
                m.Change is MandateChange.StatusChanged or MandateChange.RenewalConfirmed) ||
                e.Entity.DomainEvents.OfType<MandateTermsChanged>().Any())
            .Select(e => e.Entity).ToList();
        foreach (var grant in grants)
        {
            // Worker использует другой DbContext и мог завершить проверку после загрузки черновика.
            foreach (var tracked in db.ChangeTracker.Entries<DraftCheck>()
                .Where(e => e.State == EntityState.Unchanged && e.Entity.Gate == "MANDATE_VALID").ToList())
                tracked.State = EntityState.Detached;
            var affected = await (
                from c in db.DraftChecks
                join a in db.Applications on c.ApplicationId equals a.Id
                where a.Status == ApplicationStatus.Draft && a.AgentId == grant.AgentId && a.CompanyInn == grant.CompanyInn
                    && a.DraftRevision == c.Revision && c.Gate == "MANDATE_VALID"
                select c).ToListAsync(ct);
            foreach (var row in affected.Where(c => c.Status is not (CheckStatus.Queued or CheckStatus.Superseded)))
            {
                Reset(row);
                work.Add(new OutboxMessage { Kind = OutboxKind.DraftCheck, SubjectId = row.Id });
            }
        }
        return changed.Where(e => e.State != EntityState.Added).Select(e => (e.Entity.Id, e.Entity.DraftRevision)).ToList();
    }

    public async Task<DraftCheckList> ReadAsync(LoanApplication draft, CancellationToken ct)
    {
        var rows = await Rows(draft).AsNoTracking().OrderBy(c => c.Gate).ToListAsync(ct);
        await MarkPendingRetriesAsync(rows, ct);
        var cutoff = clock.GetUtcNow().AddDays(-1);
        foreach (var row in rows) row.IsStale = row.FinishedAt <= cutoff;
        var history = db.DraftChecks.Where(c => c.ApplicationId == draft.Id && c.Revision < draft.DraftRevision);
        var previousRevision = history.OrderByDescending(c => c.Revision).Select(c => c.Revision).Take(1);
        var previous = await history.AsNoTracking().Where(c => previousRevision.Contains(c.Revision))
            .OrderBy(c => c.Gate).ToListAsync(ct);
        foreach (var row in previous) row.IsStale = true;
        return new(draft.DraftRevision, rows) { Previous = previous };
    }

    private async Task MarkPendingRetriesAsync(List<DraftCheck> rows, CancellationToken ct)
    {
        var failed = rows.Where(row => row.Status == CheckStatus.Failed).ToList();
        if (failed.Count == 0) return;
        var ids = failed.Select(row => row.Id).ToArray();
        var pending = await db.Outbox.Where(message => message.Kind == OutboxKind.DraftCheck &&
            message.ProcessedAt == null && ids.Contains(message.SubjectId)).Select(message => message.SubjectId).ToListAsync(ct);
        foreach (var row in failed) row.RetryPending = pending.Contains(row.Id);
    }

    public Task<DraftCheckList> PrepareSendAsync(LoanApplication draft, CancellationToken ct) =>
        RefreshAsync(draft, retry: false, ct);

    public async Task<DraftCheckList> RetryAsync(LoanApplication draft, CancellationToken ct)
    {
        await RefreshAsync(draft, retry: true, ct);
        return await ReadAsync(draft, ct);
    }

    private IQueryable<DraftCheck> Rows(LoanApplication draft) =>
        db.DraftChecks.Where(c => c.ApplicationId == draft.Id && c.Revision == draft.DraftRevision);

    private async Task<DraftCheckList> RefreshAsync(LoanApplication draft, bool retry, CancellationToken ct)
    {
        if (draft.Status != ApplicationStatus.Draft) throw new DomainException("Для проверки нужен черновик до отправки");
        var now = clock.GetUtcNow();
        foreach (var entry in db.ChangeTracker.Entries<DraftCheck>()
            .Where(e => e.State == EntityState.Unchanged && e.Entity.ApplicationId == draft.Id).ToList())
            entry.State = EntityState.Detached;
        var rows = await Rows(draft).ToListAsync(ct);
        await MarkPendingRetriesAsync(rows, ct);
        var queue = rows.Where(c => !c.RetryPending &&
            c.Status is not (CheckStatus.Queued or CheckStatus.Running or CheckStatus.Superseded) &&
            (c.FinishedAt <= now.AddDays(-1) || retry && c.Status is (CheckStatus.Warning or CheckStatus.Blocked or CheckStatus.Failed)))
            .ToList();
        foreach (var code in DraftGates.For(draft.Channel).Except(rows.Select(c => c.Gate)))
        {
            var missing = new DraftCheck { ApplicationId = draft.Id, Revision = draft.DraftRevision, Gate = code };
            db.DraftChecks.Add(missing);
            rows.Add(missing);
            queue.Add(missing);
        }
        foreach (var row in queue)
        {
            Reset(row);
            db.Outbox.Add(new OutboxMessage { Kind = OutboxKind.DraftCheck, SubjectId = row.Id, CreatedAt = now, AvailableAt = now });
        }
        if (queue.Count > 0)
        {
            // Сериализует запрос повтора и отправку той же редакции с помощью xmin заявки.
            db.Entry(draft).Property(a => a.UpdatedAt).IsModified = true;
            await db.SaveChangesAsync(ct);
        }
        return new DraftCheckList(draft.DraftRevision, rows.OrderBy(c => c.Gate).ToList());
    }

    private static void Reset(DraftCheck row)
    {
        row.Status = CheckStatus.Queued;
        row.StartedAt = row.FinishedAt = null;
        row.Message = "Ожидает проверки";
        row.Action = null;
    }
}
