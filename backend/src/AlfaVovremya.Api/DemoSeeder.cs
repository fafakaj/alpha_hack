using AlfaVovremya.Application.Applications;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Api;

/// <summary>
/// При старте применяет миграции и кладёт в очередь бэк-офиса демо-заявку завода (60 млн под залог),
/// чтобы у андеррайтера сразу было что разбирать. Идемпотентно: повторный старт дубль не создаёт.
/// </summary>
public sealed class DemoSeeder(IServiceScopeFactory scopes, IConfiguration config, ILogger<DemoSeeder> logger) : IHostedService
{
    private const string FactoryInn = "5260913900";

    public async Task StartAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (config.GetValue("Database:MigrateOnStartup", true))
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.MigrateAsync(ct);
        }
        if (!config.GetValue("Demo:Seed", true)) return;

        // Моки могут подниматься дольше API — сеем в фоне с повторами, не блокируя старт
        _ = Task.Run(() => SeedWithRetriesAsync(CancellationToken.None), CancellationToken.None);
    }

    private async Task SeedWithRetriesAsync(CancellationToken ct)
    {
        for (var attempt = 1; attempt <= 15; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await SeedFactoryAsync(scope.ServiceProvider.GetRequiredService<LoanApplicationService>(), ct);
                logger.LogInformation("Демо-заявка завода в очереди бэк-офиса");
                return;
            }
            catch (Exception ex)
            {
                logger.LogInformation("Демо-заявка пока не создана (попытка {Attempt}): {Error}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }

    /// <summary>Залог завода — цех с землёй, оценка 95 млн ₽: под него до 70%, то есть 66,5 млн, запрос 60 млн проходит по LTV.</summary>
    public static readonly Pledge FactoryPledge = new(CollateralType.RealEstate, 95_000_000m);

    public static Task SeedFactoryAsync(LoanApplicationService service, CancellationToken ct) =>
        service.SubmitAsync(
            FactoryInn,
            new SubmitApplicationCommand(ProductCode.Secured, 60_000_000, 120, "Модернизация производства", true, false, new ConsentSet(true, true, true), ApplicationSource.Manual,
                FactoryPledge),
            "Марина Ларина",
            "demo-seed-factory",
            ct);

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
