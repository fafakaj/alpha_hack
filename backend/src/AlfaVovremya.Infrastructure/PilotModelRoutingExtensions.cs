using AlfaVovremya.Application.Collection;
using AlfaVovremya.Infrastructure.Collection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AlfaVovremya.Infrastructure;

public static class PilotModelRoutingExtensions
{
    public static IServiceCollection AddPilotModelRouting(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new PilotModelLedger(configuration["PilotModelRouting:LedgerPath"],
            sp.GetRequiredService<TimeProvider>(), configuration["PilotModelRouting:WitnessPath"]));
        // A dedicated transport prevents application-wide retry, redirect, proxy or logging handlers from replaying a POST.
        services.TryAddSingleton(_ => new PilotModelProvider(new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, ActivityHeadersPropagator = null, MaxResponseHeadersLength = 16,
            PooledConnectionLifetime = TimeSpan.Zero
        })));
        services.TryAddSingleton<IPilotModelRouter>(sp => new PilotModelRouter(sp.GetRequiredService<PilotModelLedger>(),
            sp.GetRequiredService<PilotModelProvider>(), configuration, sp.GetRequiredService<TimeProvider>()));
        return services;
    }
}
