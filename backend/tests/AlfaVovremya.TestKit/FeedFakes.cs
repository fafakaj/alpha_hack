using AlfaVovremya.Application.Feed;

namespace AlfaVovremya.TestKit;

/// <summary>Лента в памяти: материалы из seed/feed.json (как при старте API) и события.</summary>
public sealed class InMemoryFeedRepository : IFeedRepository
{
    private readonly List<FeedCard> _cards = [.. FeedSeed.Load()];
    private readonly List<FeedEvent> _events = [];

    public IReadOnlyList<FeedEvent> Events => _events;

    public Task<IReadOnlyList<FeedCard>> ListCardsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FeedCard>>(_cards.OrderBy(c => c.Id, StringComparer.Ordinal).ToList());

    public Task<FeedCard?> FindCardAsync(string id, CancellationToken ct) => Task.FromResult(_cards.FirstOrDefault(c => c.Id == id));

    public Task<int> AddMissingCardsAsync(IEnumerable<FeedCard> cards, CancellationToken ct)
    {
        var missing = cards.Where(c => _cards.All(x => x.Id != c.Id)).ToList();
        _cards.AddRange(missing);
        return Task.FromResult(missing.Count);
    }

    public Task<IReadOnlySet<string>> DismissedAsync(string companyInn, CancellationToken ct) =>
        Task.FromResult<IReadOnlySet<string>>(_events.Where(e => e.CompanyInn == companyInn && e.Kind == FeedEventKind.Dismiss).Select(e => e.CardId).ToHashSet());

    public Task<IReadOnlyList<FeedEvent>> ListEventsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<FeedEvent>>(_events.ToList());

    public void AddEvents(IEnumerable<FeedEvent> events) => _events.AddRange(events);

    public Task SaveChangesAsync(CancellationToken ct) => Task.CompletedTask;
}
