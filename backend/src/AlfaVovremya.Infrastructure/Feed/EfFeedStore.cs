using System.Text.Json;
using System.Text.Json.Serialization;
using AlfaVovremya.Application;
using AlfaVovremya.Application.Backoffice;
using AlfaVovremya.Application.Feed;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Infrastructure.Feed;

public sealed class FeedArticleRow
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Source { get; set; } = "";
    public string Targeting { get; set; } = "{}";
    public bool Active { get; set; }
    public int Priority { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>Журнал ленты: показ или клик по карточке. ИНН — чтобы считать уникальных клиентов, без персональных данных.</summary>
public sealed class FeedEventRow
{
    public long Id { get; set; }
    public string CompanyInn { get; set; } = "";
    public string ItemId { get; set; } = "";
    public string ItemKind { get; set; } = "";
    public string Type { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

public sealed class EfFeedStore(AppDbContext db) : IFeedStore, IFeedAnalytics
{
    public async Task<IReadOnlyList<FeedArticle>> ListAsync(bool activeOnly, CancellationToken ct) =>
        (await db.FeedArticles.AsNoTracking().Where(a => !activeOnly || a.Active).OrderBy(a => a.Id).ToListAsync(ct)).Select(ToArticle).ToList();

    public async Task<FeedArticle?> FindAsync(string id, CancellationToken ct) =>
        await db.FeedArticles.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) is { } row ? ToArticle(row) : null;

    public async Task SaveAsync(FeedArticle article, CancellationToken ct)
    {
        var row = await db.FeedArticles.FirstOrDefaultAsync(a => a.Id == article.Id, ct);
        if (row is null)
        {
            row = new FeedArticleRow { Id = article.Id };
            db.FeedArticles.Add(row);
        }
        row.Kind = article.Kind.ToString();
        row.Title = article.Title;
        row.Body = article.Body;
        row.Source = article.Source;
        row.Targeting = JsonSerializer.Serialize(article.Targeting, Json.Options);
        row.Active = article.Active;
        row.Priority = article.Priority;
        row.UpdatedAt = article.UpdatedAt;
        row.UpdatedBy = article.UpdatedBy;
        await db.SaveChangesAsync(ct);
    }

    public async Task RecordAsync(string companyInn, IReadOnlyList<FeedEvent> events, DateTimeOffset at, CancellationToken ct)
    {
        db.FeedEvents.AddRange(events.Select(e => new FeedEventRow
        {
            CompanyInn = companyInn,
            ItemId = e.ItemId.Length > 80 ? e.ItemId[..80] : e.ItemId,
            ItemKind = e.ItemKind.ToString(),
            Type = e.Type.ToString(),
            At = at,
        }));
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<FeedEventCount>> CountsAsync(DateTimeOffset since, CancellationToken ct)
    {
        var rows = await db.FeedEvents.AsNoTracking()
            .Where(e => e.At >= since)
            .GroupBy(e => new { e.ItemKind, e.Type })
            .Select(g => new { g.Key.ItemKind, g.Key.Type, Events = g.Count(), Companies = g.Select(e => e.CompanyInn).Distinct().Count() })
            .ToListAsync(ct);
        return rows
            .Where(r => Enum.TryParse<FeedKind>(r.ItemKind, out _) && Enum.TryParse<FeedEventType>(r.Type, out _))
            .Select(r => new FeedEventCount(Enum.Parse<FeedKind>(r.ItemKind), Enum.Parse<FeedEventType>(r.Type), r.Events, r.Companies))
            .ToList();
    }

    /// <summary>Стартовый контент ленты (feed-articles.json, вшит в сборку) — если таблица пуста.</summary>
    public static async Task SeedAsync(AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (await db.FeedArticles.AnyAsync(ct)) return;
        await using var stream = typeof(EfFeedStore).Assembly.GetManifestResourceStream("feed-articles.json")
            ?? throw new InvalidOperationException("feed-articles.json не вшит в сборку");
        var seed = await JsonSerializer.DeserializeAsync<List<SeedArticle>>(stream, SeedOptions, ct) ?? [];
        var store = new EfFeedStore(db);
        foreach (var a in seed)
            await store.SaveAsync(new FeedArticle(a.Id, a.Kind, a.Title, a.Body, a.Source, a.Targeting, a.Active, a.Priority, clock.GetUtcNow(), "Начальный контент"), ct);
    }

    private sealed record SeedArticle(string Id, FeedKind Kind, string Title, string Body, string Source, bool Active, int Priority, FeedTargeting Targeting);

    private static readonly JsonSerializerOptions SeedOptions = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static FeedArticle ToArticle(FeedArticleRow row) => new(
        row.Id,
        Enum.TryParse<FeedKind>(row.Kind, out var kind) ? kind : FeedKind.News,
        row.Title,
        row.Body,
        row.Source,
        JsonSerializer.Deserialize<FeedTargeting>(row.Targeting, Json.Options) ?? new FeedTargeting(),
        row.Active,
        row.Priority,
        row.UpdatedAt,
        row.UpdatedBy);
}

/// <summary>Содержимое документов — в Postgres (bytea). Порт тот же, что для S3/MinIO в целевой версии.</summary>
public sealed class EfDocumentStore(AppDbContext db, TimeProvider clock) : IDocumentStore
{
    public async Task SaveAsync(Guid applicationId, Guid documentId, string contentType, byte[] content, CancellationToken ct)
    {
        db.DocumentContents.Add(new DocumentContent { ApplicationId = applicationId, DocumentId = documentId, ContentType = contentType, Content = content, StoredAt = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
    }

    public async Task<(string ContentType, byte[] Content)?> LoadAsync(Guid documentId, CancellationToken ct) =>
        await db.DocumentContents.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == documentId, ct) is { } doc ? (doc.ContentType, doc.Content) : null;
}
