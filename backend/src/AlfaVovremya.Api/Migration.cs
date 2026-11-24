using AlfaVovremya.Infrastructure.Persistence;

namespace AlfaVovremya.Api;

/// <summary>
/// Режим <c>--migrate</c>: применить миграции, добавить материалы ленты и демо-данные, выйти. Так базу готовит один
/// процесс, а не каждый экземпляр API и worker наперегонки. Недоступные моки запуск стенда не останавливают:
/// без демо-данных он работает, без таблиц — нет.
/// </summary>
public static class Migration
{
    public const string Argument = "--migrate";

    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken ct = default)
    {
        await ActivatorUtilities.CreateInstance<DatabaseMigrator>(services).StartAsync(ct);
        await ActivatorUtilities.CreateInstance<FeedSeeder>(services).StartAsync(ct);
        if (services.GetRequiredService<IConfiguration>().GetValue("Demo:Seed", true))
            await ActivatorUtilities.CreateInstance<DemoSeeder>(services).SeedWithRetriesAsync(ct);
        return 0;
    }
}
