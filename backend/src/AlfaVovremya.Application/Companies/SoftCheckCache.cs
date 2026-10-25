using System.Collections.Concurrent;
using AlfaVovremya.Domain.Borrowers;

namespace AlfaVovremya.Application.Companies;

/// <summary>
/// Мягкая оценка для радара — снимок источников (с мягким запросом в БКИ) на компанию, живёт 5 минут.
/// Открытие кабинета и ленты не ходит в бюро каждый раз. Сбой источника не кэшируется: следующий запрос попробует снова.
/// </summary>
public sealed class SoftCheckCache(TimeProvider clock)
{
    public static readonly TimeSpan TimeToLive = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, EnrichmentSnapshot Snapshot)> _items = new();

    public async Task<EnrichmentSnapshot> GetOrCollectAsync(string inn, Func<Task<EnrichmentSnapshot>> collect)
    {
        var now = clock.GetUtcNow();
        if (_items.TryGetValue(inn, out var cached) && now - cached.At < TimeToLive) return cached.Snapshot;
        var snapshot = await collect();
        _items[inn] = (now, snapshot);
        return snapshot;
    }

    /// <summary>Сброс демо-стенда: оценки считаются заново.</summary>
    public void Clear() => _items.Clear();
}
