using AlfaVovremya.Application;
using AlfaVovremya.Application.Offers;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Infrastructure.Pipeline;

/// <summary>Раз в сутки ставит всех клиентов в очередь расчёта предложений (J1-R2). Сам расчёт — в <see cref="OfferScanHandler"/>.</summary>
public sealed class OfferScheduler(IServiceScopeFactory scopes, ILogger<OfferScheduler> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Не на старте: сразу после запуска стенда очередь свободна для заявок
        using var timer = new PeriodicTimer(Every);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var gateway = scope.ServiceProvider.GetRequiredService<IBorrowerDataGateway>();
                var offers = scope.ServiceProvider.GetRequiredService<IOfferRepository>();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var registered = await db.ClientCredentials.Select(c => c.Inn).ToListAsync(stoppingToken);
                foreach (var inn in registered)
                    await offers.QueueScanAsync(inn, stoppingToken);
                var demo = await gateway.ListDemoCompaniesAsync(stoppingToken);
                foreach (var inn in demo.Select(company => company.Inn).Except(registered))
                    await offers.QueueScanAsync(inn, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Ежедневный расчёт предложений не поставлен в очередь");
            }
        }
    }
}
