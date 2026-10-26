using System.Collections.Concurrent;
using Polly.CircuitBreaker;

namespace AlfaVovremya.Infrastructure.External;

/// <summary>
/// Состояние предохранителя каждого внешнего источника — для /metrics. Обновляют колбэки circuit breaker
/// (см. <see cref="DependencyInjection.AddExternalSources"/>): pipeline у каждого источника свой.
/// </summary>
public sealed class ExternalCircuits
{
    /// <summary>Источники mock-external: до первого отказа предохранитель замкнут.</summary>
    public static readonly string[] Sources = ["egrul", "pb", "girbo", "bki", "rko"];

    private readonly ConcurrentDictionary<string, CircuitState> _states = new(Sources.Select(s => KeyValuePair.Create(s, CircuitState.Closed)));

    public void Set(string source, CircuitState state) => _states[source] = state;

    public IReadOnlyList<KeyValuePair<string, CircuitState>> Snapshot() => [.. _states.OrderBy(s => s.Key, StringComparer.Ordinal)];
}
