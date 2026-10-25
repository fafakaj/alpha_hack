using System.Text.Json;
using System.Text.Json.Serialization;

namespace AlfaVovremya.Application.Feed;

/// <summary>Исходный набор материалов ленты — seed/feed.json, вшит в сборку (в образе API папки seed нет).</summary>
public static class FeedSeed
{
    private const string ResourceName = "AlfaVovremya.Feed.feed.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper) },
    };

    public static IReadOnlyList<FeedCard> Load()
    {
        using var stream = typeof(FeedSeed).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Нет ресурса {ResourceName}");
        var raw = JsonSerializer.Deserialize<List<CardJson>>(stream, Json) ?? [];
        return raw.Select(c => new FeedCard(c.Id, c.Kind, c.Title, c.Body, c.Source, c.Priority, c.Audience, c.Action, c.Boosts, c.StartsOn, c.EndsOn)).ToList();
    }

    private sealed record CardJson(
        string Id,
        FeedKind Kind,
        string Title,
        string Body,
        string? Source,
        int Priority,
        FeedAudience? Audience,
        FeedAction? Action,
        IReadOnlyList<FeedBoost>? Boosts,
        DateOnly? StartsOn,
        DateOnly? EndsOn);
}
