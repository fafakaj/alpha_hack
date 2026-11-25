using System.Diagnostics;

namespace AlfaVovremya.Infrastructure.Observability;

/// <summary>Источник собственных спанов: шаг worker-а продолжает трассу запроса, который поставил сообщение в очередь (J12-R2).</summary>
public static class Tracing
{
    public const string SourceName = "AlfaVovremya";

    private static readonly ActivitySource Source = new(SourceName);

    /// <summary>Контекст W3C для записи в сообщение; null — трассы нет.</summary>
    public static string? Current => Activity.Current is { IdFormat: ActivityIdFormat.W3C, Id: { } id } ? id : null;

    public static Activity? StartStep(string kind, string? traceParent)
    {
        ActivityContext.TryParse(traceParent, null, out var parent);
        var activity = Source.StartActivity($"outbox {kind}", ActivityKind.Consumer, parent);
        activity?.SetTag("messaging.system", "postgresql-outbox");
        activity?.SetTag("messaging.destination", kind);
        return activity;
    }
}
