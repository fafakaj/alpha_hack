using AlfaVovremya.Application.Feed;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Api;

/// <summary>
/// При старте добавляет в ленту материалы из seed/feed.json, которых ещё нет в базе. Настройки банка
/// (включено, приоритет) у существующих карточек не трогает. Миграции к этому моменту применены: <see cref="DatabaseMigrator"/> регистрируется в AddInfrastructure раньше.
/// </summary>
public sealed class FeedSeeder(IServiceScopeFactory scopes, ILogger<FeedSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var added = await scope.ServiceProvider.GetRequiredService<IFeedRepository>().AddMissingCardsAsync(FeedSeed.Load(), ct);
        if (added > 0) logger.LogInformation("В ленту добавлено материалов: {Count}", added);
    }

    /// <summary>Сброс демо-стенда: события ленты удаляются, материалы возвращаются к seed.</summary>
    public static async Task ResetAsync(AppDbContext db, CancellationToken ct)
    {
        await db.Set<FeedEvent>().ExecuteDeleteAsync(ct);
        await db.Set<FeedCard>().ExecuteDeleteAsync(ct);
        await new EfFeedRepository(db).AddMissingCardsAsync(FeedSeed.Load(), ct);
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
