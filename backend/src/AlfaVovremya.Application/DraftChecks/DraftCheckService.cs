using AlfaVovremya.Application.Agents;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.DraftChecks;

namespace AlfaVovremya.Application.DraftChecks;

public sealed class ChecksRunningException(int retryAfterSeconds)
    : StaleVersionException("Проверки черновика ещё идут — обновите результат через пару секунд")
{
    public int RetryAfterSeconds { get; } = retryAfterSeconds;
}

public sealed record DraftCheckSummary(bool Finished, IReadOnlyList<string> Checked, bool HasWarnings);

public sealed class DraftCheckService(IDraftCheckStore checks, ILoanApplicationRepository applications, AgentDraftService drafts)
{
    public static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(5);

    public async Task<IReadOnlyList<(DraftGateCode Gate, DraftCheckStatus Status, string Message, string? Action)>> ListAsync(
        AgentRef agent, string inn, Guid id, CancellationToken ct) =>
        await StatesAsync(await drafts.GetAsync(agent, inn, id, ct), ct);

    public async Task RetryAsync(AgentRef agent, string inn, Guid id, CancellationToken ct)
    {
        var draft = await drafts.GetAsync(agent, inn, id, ct, MandateRights.PrepareApplications);
        await checks.RetryAsync(draft, ct);
    }

    public async Task<LoanApplication> SendAsync(AgentRef agent, string inn, Guid id, bool acknowledgeWarnings, CancellationToken ct)
    {
        try
        {
            return await drafts.SendAsync(agent, inn, id, ct, acknowledgeWarnings);
        }
        catch (DraftChecksPendingException)
        {
            throw new ChecksRunningException(2);
        }
    }

    public async Task<DraftCheckSummary> SummaryForClientAsync(LoanApplication draft, CancellationToken ct)
    {
        var states = await StatesAsync(draft, ct);
        var names = new Dictionary<DraftGateCode, string>
        {
            [DraftGateCode.TermsAllowed] = "условия",
            [DraftGateCode.NoDuplicate] = "дубли",
            [DraftGateCode.DocsReady] = "комплектность"
        };
        return new(
            states.All(s => s.Status is DraftCheckStatus.Passed or DraftCheckStatus.Warning or DraftCheckStatus.Failed),
            [.. states.Where(s => names.ContainsKey(s.Gate) && s.Status == DraftCheckStatus.Passed).Select(s => names[s.Gate])],
            states.Any(s => s.Status is DraftCheckStatus.Warning or DraftCheckStatus.Failed));
    }

    // Обработка сообщений прежней версии. Работу выполняют те же обработчики отдельных гейтов.
    public async Task<(bool Done, bool NeedsRetry)> RunAsync(Guid id, int revision, CancellationToken ct)
    {
        var draft = await applications.FindAsync(id, ct);
        if (draft is null || draft.DraftRevision != revision || draft.Status != ApplicationStatus.Draft)
            return (false, false);
        await checks.RetryAsync(draft, ct);
        return (true, false);
    }

    private async Task<IReadOnlyList<(DraftGateCode Gate, DraftCheckStatus Status, string Message, string? Action)>> StatesAsync(
        LoanApplication draft, CancellationToken ct)
    {
        var rows = (await checks.ReadAsync(draft, ct)).Items.ToDictionary(row => row.Gate);
        return [.. Enum.GetValues<DraftGateCode>().Select(code =>
            rows.TryGetValue(DraftGates.Name(code), out var row) && Enum.TryParse<DraftCheckStatus>(row.Status.ToString(), out var status)
                ? (code, status, row.Message, row.Action)
                : (code, DraftCheckStatus.Queued, "Ждёт проверки", (string?)null))];
    }
}
