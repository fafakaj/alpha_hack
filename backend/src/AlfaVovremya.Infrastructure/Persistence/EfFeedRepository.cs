using System.Text.Json;
using AlfaVovremya.Application.Feed;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlfaVovremya.Infrastructure.Persistence;

public sealed class EfFeedRepository(AppDbContext db) : IFeedRepository
{
    public async Task<IReadOnlyList<FeedCard>> ListCardsAsync(CancellationToken ct) =>
        await db.Set<FeedCard>().OrderBy(c => c.Id).ToListAsync(ct);

    public Task<FeedCard?> FindCardAsync(string id, CancellationToken ct) =>
        db.Set<FeedCard>().FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<int> AddMissingCardsAsync(IEnumerable<FeedCard> cards, CancellationToken ct)
    {
        var existing = (await db.Set<FeedCard>().Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        var missing = cards.Where(c => !existing.Contains(c.Id)).ToList();
        if (missing.Count == 0) return 0;
        db.Set<FeedCard>().AddRange(missing);
        await db.SaveChangesAsync(ct);
        return missing.Count;
    }

    public async Task<IReadOnlySet<string>> DismissedAsync(string companyInn, CancellationToken ct) =>
        (await db.Set<FeedEvent>()
            .Where(e => e.CompanyInn == companyInn && e.Kind == FeedEventKind.Dismiss)
            .Select(e => e.CardId)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();

    public async Task<IReadOnlyList<FeedEvent>> ListEventsAsync(CancellationToken ct) =>
        await db.Set<FeedEvent>().AsNoTracking().ToListAsync(ct);

    public void AddEvents(IEnumerable<FeedEvent> events) => db.Set<FeedEvent>().AddRange(events);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}

/// <summary>Схема таблиц ленты: материалы (feed_cards) и события показов, кликов, скрытий и заявок (feed_events).</summary>
internal static class FeedModelConfiguration
{
    public static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FeedCard>(b =>
        {
            b.ToTable("feed_cards");
            b.HasKey(c => c.Id);
            b.Property(c => c.Id).HasMaxLength(FeedCard.MaxIdLength).ValueGeneratedNever();
            b.Property(c => c.Kind).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.Title).HasMaxLength(200);
            b.Property(c => c.Body).HasMaxLength(1000);
            b.Property(c => c.Source).HasMaxLength(200);
            b.Property(c => c.UpdatedBy).HasMaxLength(100);
            JsonColumn(b.Property(c => c.Audience));
            JsonColumn(b.Property(c => c.Action));
            JsonColumn(b.Property(c => c.Boosts));
        });

        modelBuilder.Entity<FeedEvent>(b =>
        {
            b.ToTable("feed_events");
            b.HasKey(e => e.Id);
            b.Property(e => e.CompanyInn).HasMaxLength(12).IsRequired();
            b.Property(e => e.CardId).HasMaxLength(FeedCard.MaxIdLength).IsRequired();
            b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(e => new { e.CompanyInn, e.Kind });
            b.HasIndex(e => e.ApplicationId);
        });
    }

    private static void JsonColumn<T>(PropertyBuilder<T> property) where T : class?
    {
        property
            .HasColumnType("jsonb")
            .HasConversion(
                v => v == null ? null : JsonSerializer.Serialize(v, Json.Options),
                v => v == null ? default! : JsonSerializer.Deserialize<T>(v, Json.Options)!,
                new ValueComparer<T>(
                    (a, b) => JsonSerializer.Serialize(a, Json.Options) == JsonSerializer.Serialize(b, Json.Options),
                    v => v == null ? 0 : JsonSerializer.Serialize(v, Json.Options).GetHashCode(),
                    v => v == null ? default! : JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, Json.Options), Json.Options)!));
    }
}
