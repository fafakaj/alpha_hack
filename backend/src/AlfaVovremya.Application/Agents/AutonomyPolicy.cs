using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Agents;

public static class AutonomyPolicy
{
    public const string CreateDraft = "CREATE_DRAFT";
    public const string RequestDocument = "REQUEST_DOCUMENT";
    public const string RetryChecks = "RETRY_CHECKS";

    public static IReadOnlyList<string> Tools { get; } = Array.AsReadOnly(new[] { CreateDraft, RequestDocument, RetryChecks });

    public static int Maximum(string role, string tool) =>
        role == "agent" && Tools.Contains(tool, StringComparer.Ordinal) ? 3 : 0;

    public static void Require(string role, string tool, int level, int configured)
    {
        if (level is < 2 or > 3 || level > Math.Min(Maximum(role, tool), configured))
            throw new DomainException("Этот уровень автономии или инструмент недоступен");
    }
}

public sealed class AiActionLimitException() : DomainException("Достигнут часовой лимит подтверждённых действий агента");
