using AlfaVovremya.Application;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.DraftChecks;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Infrastructure.Pipeline;

public sealed class DraftCheckHandler(AppDbContext db, IServiceProvider scope, TimeProvider clock) : IOutboxHandler
{
    public OutboxKind Kind => OutboxKind.DraftCheck;

    public async Task<StepResult> HandleAsync(OutboxWork work, CancellationToken ct)
    {
        // Сообщения прежней версии указывали на заявку и редакцию, новые — на строку гейта.
        if (int.TryParse(work.Step, out var revision))
        {
            var legacy = await scope.GetRequiredService<DraftCheckService>().RunAsync(work.SubjectId, revision, ct);
            return legacy.Done ? StepResult.Finished : StepResult.Skipped;
        }
        var check = await db.DraftChecks.SingleOrDefaultAsync(c => c.Id == work.SubjectId, ct);
        if (check is null || check.Status is not (CheckStatus.Queued or CheckStatus.Running or CheckStatus.Failed)) return StepResult.Skipped;

        var draft = await db.Applications.AsNoTracking().SingleOrDefaultAsync(a => a.Id == check.ApplicationId, ct);
        if (draft is not null && draft.DraftRevision == check.Revision && draft.Status != ApplicationStatus.Draft)
            return StepResult.Skipped;
        if (draft is null || draft.DraftRevision != check.Revision)
        {
            check.Status = CheckStatus.Superseded;
            check.FinishedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            return StepResult.Skipped;
        }

        if (!await StartAsync(check, ct)) return StepResult.Skipped;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DraftCheckService.GateTimeout);
        try
        {
            var gate = scope.GetServices<IDraftGate>().Single(g => DraftGates.Name(g.Code) == check.Gate);
            var result = await gate.CheckAsync(draft, timeout.Token).WaitAsync(timeout.Token);
            check.Status = Enum.Parse<CheckStatus>(result.Status.ToString());
            check.Message = result.Message;
            check.Action = result.Action;
            check.FinishedAt = clock.GetUtcNow();
        }
        catch (Exception ex) when (ex is ExternalSourceUnavailableException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            check.Status = CheckStatus.Failed;
            check.FinishedAt = clock.GetUtcNow();
            check.Action = "Повторить проверку";
            check.Message = "Источник не ответил вовремя. Проверка повторится автоматически";
            await db.SaveChangesAsync(ct);
            return StepResult.RetryLater;
        }
        await db.SaveChangesAsync(ct);
        return StepResult.Finished;
    }

    private async Task<bool> StartAsync(DraftCheck check, CancellationToken ct)
    {
        // Только Failed допускает отправку до автоматического повтора. Смена xmin заявки
        // не позволяет зафиксировать отправку с устаревшим результатом после начала повтора.
        await using var tx = check.Status == CheckStatus.Failed ? await db.Database.BeginTransactionAsync(ct) : null;
        if (tx is not null)
        {
            var active = await db.Applications
                .Where(a => a.Id == check.ApplicationId && a.DraftRevision == check.Revision && a.Status == ApplicationStatus.Draft)
                .ExecuteUpdateAsync(update => update.SetProperty(a => a.UpdatedAt, a => a.UpdatedAt), ct);
            if (active == 0) return false;
        }
        check.Status = CheckStatus.Running;
        check.Message = "Идёт проверка";
        check.StartedAt = clock.GetUtcNow();
        check.FinishedAt = null;
        check.Action = null;
        check.Attempt++;
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return true;
    }

    public async Task DeadLetteredAsync(OutboxWork work, bool sourceUnavailable, CancellationToken ct)
    {
        var check = await db.DraftChecks.SingleOrDefaultAsync(c => c.Id == work.SubjectId, ct);
        if (check is null || check.Status is not (CheckStatus.Queued or CheckStatus.Running or CheckStatus.Failed)) return;

        check.Status = sourceUnavailable ? CheckStatus.Failed : CheckStatus.Blocked;
        check.Message = sourceUnavailable
            ? "Источник недоступен после повторов. Можно повторить проверку или подтвердить предупреждение"
            : "Не удалось выполнить проверку. Повторите её перед отправкой";
        check.Action = "Повторить проверку";
        check.FinishedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }
}
