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

    private readonly ConcurrentDictionary<(string Source, string Result), long> _calls = new();

    /// <summary>Попытка вызова источника: ok — ответил, refused — 4xx, error — 5xx, no_answer — сеть или таймаут.</summary>
    public void Count(string source, string result)
    {
        // Только известные источники: метка не должна расти вместе с путями
        if (Sources.Contains(source)) _calls.AddOrUpdate((source, result), 1, (_, n) => n + 1);
    }

    public IReadOnlyList<(string Source, string Result, long Count)> Calls() =>
        [.. _calls.Select(c => (c.Key.Source, c.Key.Result, c.Value)).OrderBy(c => c.Source, StringComparer.Ordinal).ThenBy(c => c.Result, StringComparer.Ordinal)];

    public IReadOnlyList<KeyValuePair<string, CircuitState>> Snapshot() => [.. _states.OrderBy(s => s.Key, StringComparer.Ordinal)];
}
