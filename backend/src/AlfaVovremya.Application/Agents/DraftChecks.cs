using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Agents;

public enum CheckStatus { Queued, Running, Passed, Warning, Blocked, Failed, Superseded }

public sealed class DraftCheck
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid ApplicationId { get; init; }
    public int Revision { get; init; }
    public required string Gate { get; init; }
    public CheckStatus Status { get; set; } = CheckStatus.Queued;
    public string Message { get; set; } = "Ожидает проверки";
    public string? Action { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public int Attempt { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool RetryPending { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool IsStale { get; set; }
    public uint Version { get; set; }
}

public sealed record DraftCheckList(int Revision, IReadOnlyList<DraftCheck> Items)
{
    public IReadOnlyList<DraftCheck> Previous { get; init; } = [];

    // xmin меняется при каждом результате и повторе. Порядок выдачи строк не должен влиять на отпечаток.
    public string Token
    {
        get
        {
            var versions = Items.OrderBy(c => c.Gate, StringComparer.Ordinal)
                .Select(c => FormattableString.Invariant($"{c.Id:N}/{c.Version}/{c.Status}/{c.Attempt}/{c.RetryPending}"));
            var bytes = System.Text.Encoding.UTF8.GetBytes(string.Join("|", versions));
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        }
    }
}

public sealed record ViewedDraftChecks(int? Revision, string? Token);

public interface IDraftCheckStore
{
    Task<DraftCheckList> ReadAsync(LoanApplication application, CancellationToken ct);
    Task<DraftCheckList> PrepareSendAsync(LoanApplication application, CancellationToken ct);
    Task<DraftCheckList> RetryAsync(LoanApplication application, CancellationToken ct);
}

public sealed class DraftChecksPendingException() : DomainException("Проверки ещё идут. Обновите результат через две секунды.");

public sealed class DraftChecksBlockedException(IReadOnlyList<string> messages) : DomainException(string.Join(". ", messages))
{
    public IReadOnlyList<string> Messages => messages;
}

public static class DraftCheckPolicy
{
    public static string? Validate(DraftCheckList list, bool acknowledge, ApplicationChannel channel = ApplicationChannel.Agent)
    {
        var byCode = list.Items.ToDictionary(c => c.Gate);
        if (DraftGates.For(channel).Any(code => !byCode.ContainsKey(code)) ||
            list.Items.Any(c => c.RetryPending || c.Status is CheckStatus.Running or CheckStatus.Queued or CheckStatus.Superseded))
            throw new DraftChecksPendingException();

        var blocked = list.Items.Where(c => c.Status == CheckStatus.Blocked).Select(c => c.Message).ToArray();
        if (blocked.Length > 0) throw new DraftChecksBlockedException(blocked);

        var warnings = list.Items.Where(c => c.Status is CheckStatus.Warning or CheckStatus.Failed).Select(c => c.Gate).ToArray();
        if (warnings.Length == 0) return null;
        if (!acknowledge)
            throw new DomainException("Проверьте предупреждения и подтвердите отправку: " + string.Join(", ", warnings));

        return (channel == ApplicationChannel.Agent ? "Агент" : "Клиент") + " подтвердил предупреждения: " + string.Join(", ", warnings);
    }
}
