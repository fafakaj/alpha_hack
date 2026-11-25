using AlfaVovremya.Application;
using AlfaVovremya.Application.Offers;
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
                foreach (var company in await gateway.ListDemoCompaniesAsync(stoppingToken)) await offers.QueueScanAsync(company.Inn, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Ежедневный расчёт предложений не поставлен в очередь");
            }
        }
    }
}
