namespace AlfaVovremya.Application.Collection;

/// <summary>Internal collection boundary. The caller selects fragments from the current authorized revision.
/// Recheck access and revision before applying a candidate. A candidate never changes dossier state.</summary>
public interface IPilotModelRouter
{
    Task<PilotModelResult> RouteAsync(PilotModelRequest request, CancellationToken ct = default);
    Task<string?> DocumentAdviceAsync(Guid deal, Guid source, int version, string context, CancellationToken ct) =>
        Task.FromResult<string?>(null);
}

public enum PilotModelTask { InterpretTerm, ClarifyingQuestion, Summary }
public enum PilotModelRoute { Rules, RouterAi, LocalQwen }

/// <summary>Id is a server-issued source identifier. Text is the smallest approved passage.</summary>
public sealed record PilotModelFragment(Guid Id, string Text);

/// <summary>OperationId is stable across retries. DealId, Revision and permissions come from the server.
/// Supply only material permitted for local processing. ExternalPermission covers the whole packet.
/// For question and summary tasks supply TemplateText from the deterministic collection rules.</summary>
public sealed record PilotModelRequest(
    Guid DealId, long Revision, Guid OperationId, PilotModelTask Task,
    IReadOnlyList<PilotModelFragment> Fragments, bool ExternalPermission = false, string? TemplateText = null);

public sealed record PilotTermCandidate(int Months, Guid SourceId, string Quote);

public sealed record PilotModelResult(
    PilotModelRoute Route, string Reason, DateTimeOffset CompletedAt, PilotTermCandidate? Candidate = null,
    string? TemplateText = null);
