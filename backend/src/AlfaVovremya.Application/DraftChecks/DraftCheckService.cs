using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.DraftChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Application.DraftChecks;

public interface IDraftCheckRepository
{
    Task<IReadOnlyList<DraftCheck>> ListAsync(Guid applicationId, int revision, CancellationToken ct);
    void Add(DraftCheck check);
    Task SaveChangesAsync(CancellationToken ct);

    /// <summary>Поставить проверку редакции в очередь; уже ждущую второй раз не ставит.</summary>
    Task QueueAsync(Guid applicationId, int revision, CancellationToken ct);
}

/// <summary>Проверки ещё идут: повторить через RetryAfterSeconds (HTTP 409).</summary>
public sealed class ChecksRunningException(int retryAfterSeconds) : StaleVersionException("Проверки черновика ещё идут — повторите через пару секунд")
{
    public int RetryAfterSeconds { get; } = retryAfterSeconds;
}

/// <summary>Итог для клиента: без внутренних сообщений.</summary>
public sealed record DraftCheckSummary(bool Finished, IReadOnlyList<string> Checked, bool HasWarnings);

/// <summary>
/// Проверки черновика агента в фоне (J17). Агент их не ждёт: видит результаты, когда они готовы, а отправка клиенту сверяется с ними.
/// Методы для API агента: ListAsync, RetryAsync, SendAsync — HTTP-методы в кабинете агента (A5).
/// </summary>
public sealed class DraftCheckService(
    IDraftCheckRepository checks,
    ILoanApplicationRepository applications,
    AgentDraftService drafts,
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<DraftCheckService> logger)
{
    public static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(5);
    private const int RetryAfterSeconds = 2;

    /// <summary>Все гейты текущей редакции; ещё не начатые — Queued.</summary>
    public async Task<IReadOnlyList<(DraftGateCode Gate, DraftCheckStatus Status, string Message, string? Action)>> ListAsync(AgentRef agent, string inn, Guid id, CancellationToken ct)
    {
        var draft = await drafts.GetAsync(agent, inn, id, ct);
        return await StatesAsync(draft, ct);
    }

    public async Task RetryAsync(AgentRef agent, string inn, Guid id, CancellationToken ct)
    {
        var draft = await drafts.GetAsync(agent, inn, id, ct);
        if (draft.Status != ApplicationStatus.Draft) throw new DomainException("Проверять можно только черновик");
        await checks.QueueAsync(id, draft.DraftRevision, ct);
    }

    /// <summary>Отправить клиенту с учётом проверок. Идут — 409; заблокировано — 422 со списком; предупреждения — нужно подтверждение.</summary>
    public async Task<LoanApplication> SendAsync(AgentRef agent, string inn, Guid id, bool acknowledgeWarnings, CancellationToken ct)
    {
        var draft = await drafts.GetAsync(agent, inn, id, ct);
        var states = await StatesAsync(draft, ct);
        if (states.Any(s => s.Status is DraftCheckStatus.Queued or DraftCheckStatus.Running)) throw new ChecksRunningException(RetryAfterSeconds);
        var blocked = states.Where(s => s.Status == DraftCheckStatus.Blocked).ToList();
        if (blocked.Count > 0) throw new DomainException("Отправить нельзя: " + string.Join("; ", blocked.Select(b => b.Message)));
        // Сбой источника продажу не останавливает: с подтверждением отправить можно (R6)
        var warnings = states.Where(s => s.Status is DraftCheckStatus.Warning or DraftCheckStatus.Failed).ToList();
        if (warnings.Count > 0 && !acknowledgeWarnings) throw new DomainException("Подтвердите предупреждения: " + string.Join("; ", warnings.Select(w => w.Message)));
        if (warnings.Count > 0)
        {
            draft.NoteByAgent(agent, "Отправлено с предупреждениями: " + string.Join("; ", warnings.Select(w => w.Message)), clock.GetUtcNow());
            await applications.SaveChangesAsync(ct);
        }
        return await drafts.SendAsync(agent, inn, id, ct);
    }

    public async Task<DraftCheckSummary> SummaryForClientAsync(LoanApplication application, CancellationToken ct)
    {
        var states = await StatesAsync(application, ct);
        var names = new Dictionary<DraftGateCode, string> { [DraftGateCode.DocsReady] = "комплектность", [DraftGateCode.TermsAllowed] = "условия", [DraftGateCode.NoDuplicate] = "дубли" };
        return new(states.All(s => s.Status is not (DraftCheckStatus.Queued or DraftCheckStatus.Running)),
            [.. states.Where(s => names.ContainsKey(s.Gate) && s.Status == DraftCheckStatus.Passed).Select(s => names[s.Gate])],
            states.Any(s => s.Status is DraftCheckStatus.Warning or DraftCheckStatus.Failed));
    }

    /// <summary>Прогнать гейты редакции. Параллельно, каждый в своём scope: DbContext не потокобезопасен, медленный гейт не держит остальные.</summary>
    /// <returns>false — черновика нет или он уже другой редакции.</returns>
    public async Task<(bool Done, bool NeedsRetry)> RunAsync(Guid id, int revision, CancellationToken ct)
    {
        var draft = await applications.FindAsync(id, ct);
        if (draft is null || draft.DraftRevision != revision || draft.Status is not (ApplicationStatus.Draft or ApplicationStatus.AwaitingClient)) return (false, false);
        var rows = (await checks.ListAsync(id, revision, ct)).ToDictionary(c => c.Gate);
        foreach (var gate in Enum.GetValues<DraftGateCode>())
        {
            if (rows.TryGetValue(gate, out var row)) row.Start(clock.GetUtcNow());
            else checks.Add(rows[gate] = new DraftCheck(id, revision, gate, clock.GetUtcNow()));
        }
        await checks.SaveChangesAsync(ct);

        var results = await Task.WhenAll(rows.Keys.Select(async code => (Code: code, Result: await CheckAsync(code, id, ct))));
        foreach (var (code, result) in results) rows[code].Finish(result, clock.GetUtcNow());
        await checks.SaveChangesAsync(ct);
        return (true, results.Any(r => r.Result.Status == DraftCheckStatus.Failed));
    }

    private async Task<GateResult> CheckAsync(DraftGateCode code, Guid id, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(GateTimeout);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var gate = scope.ServiceProvider.GetServices<IDraftGate>().Single(g => g.Code == code);
            var draft = await scope.ServiceProvider.GetRequiredService<ILoanApplicationRepository>().FindAsync(id, timeout.Token);
            return draft is null ? GateResult.Block("Черновика уже нет") : await gate.CheckAsync(draft, timeout.Token).WaitAsync(timeout.Token);
        }
        catch (ExternalSourceUnavailableException ex)
        {
            return new(DraftCheckStatus.Failed, $"{ex.SourceName} не отвечает: проверим позже", "Повторить проверку");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(DraftCheckStatus.Failed, "Проверка не уложилась в срок", "Повторить проверку");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Гейт {Gate} упал", code);
            return new(DraftCheckStatus.Failed, "Проверка не удалась", "Повторить проверку");
        }
    }

    private async Task<IReadOnlyList<(DraftGateCode Gate, DraftCheckStatus Status, string Message, string? Action)>> StatesAsync(LoanApplication draft, CancellationToken ct)
    {
        var rows = (await checks.ListAsync(draft.Id, draft.DraftRevision, ct)).ToDictionary(c => c.Gate);
        return [.. Enum.GetValues<DraftGateCode>().Select(g => rows.TryGetValue(g, out var r) ? (g, r.Status, r.Message, r.Action) : (g, DraftCheckStatus.Queued, "Ждёт проверки", (string?)null))];
    }
}

/// <summary>Проверка черновика из очереди: Step — редакция. Сбой источника — повтор, но не больше, чем позволит очередь.</summary>
public sealed class DraftCheckHandler(DraftCheckService service, ILogger<DraftCheckHandler> logger) : IOutboxHandler
{
    public OutboxKind Kind => OutboxKind.DraftCheck;

    public async Task<StepResult> HandleAsync(OutboxWork work, CancellationToken ct)
    {
        if (!int.TryParse(work.Step, out var revision)) throw new InvalidOperationException($"Непонятная редакция черновика: {work.Step}");
        var (done, retry) = await service.RunAsync(work.SubjectId, revision, ct);
        return !done ? StepResult.Skipped : retry ? StepResult.RetryLater : StepResult.Finished;
    }

    public Task DeadLetteredAsync(OutboxWork work, bool sourceUnavailable, CancellationToken ct)
    {
        logger.LogWarning("Проверки черновика {Id}: повторы исчерпаны, агент может отправить с подтверждением", work.SubjectId);
        return Task.CompletedTask;
    }
}
