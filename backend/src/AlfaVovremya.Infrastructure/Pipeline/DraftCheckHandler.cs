using AlfaVovremya.Application;
using AlfaVovremya.Application.Agents;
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
        var check = await db.DraftChecks.SingleOrDefaultAsync(c => c.Id == work.SubjectId, ct);
        if (check is null || check.Status is not (CheckStatus.Queued or CheckStatus.Running)) return StepResult.Skipped;

        var draft = await db.Applications.AsNoTracking().SingleOrDefaultAsync(a => a.Id == check.ApplicationId, ct);
        if (draft?.Status != ApplicationStatus.Draft || draft.DraftRevision != check.Revision)
        {
            check.Status = CheckStatus.Superseded;
            check.FinishedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            return StepResult.Skipped;
        }

        check.Status = CheckStatus.Running;
        check.Message = "Идёт проверка";
        check.StartedAt = clock.GetUtcNow();
        check.Attempt++;
        await db.SaveChangesAsync(ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var gate = scope.GetRequiredKeyedService<IDraftGate>(check.Gate);
            var result = await gate.CheckAsync(draft, timeout.Token);
            check.Status = result.Status;
            check.Message = result.Message;
            check.Action = result.Action;
            check.FinishedAt = clock.GetUtcNow();
        }
        catch (Exception ex) when (ex is ExternalSourceUnavailableException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            check.Status = CheckStatus.Queued;
            check.Message = "Источник не ответил вовремя. Проверка повторится автоматически";
            await db.SaveChangesAsync(ct);
            return StepResult.RetryLater;
        }
        await db.SaveChangesAsync(ct);
        return StepResult.Finished;
    }

    public async Task DeadLetteredAsync(OutboxWork work, bool sourceUnavailable, CancellationToken ct)
    {
        var check = await db.DraftChecks.SingleOrDefaultAsync(c => c.Id == work.SubjectId, ct);
        if (check is null || check.Status is not (CheckStatus.Queued or CheckStatus.Running)) return;

        check.Status = sourceUnavailable ? CheckStatus.Failed : CheckStatus.Blocked;
        check.Message = sourceUnavailable
            ? "Источник недоступен после повторов. Можно повторить проверку или подтвердить предупреждение"
            : "Не удалось выполнить проверку. Повторите её перед отправкой";
        check.Action = "Повторить проверку";
        check.FinishedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }
}
