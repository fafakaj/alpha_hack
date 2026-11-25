using AlfaVovremya.Infrastructure.Persistence;

namespace AlfaVovremya.Api;

/// <summary>
/// При старте готовит демо-данные (<see cref="DemoData"/>). Идемпотентно: повторный старт дублей не создаёт.
/// </summary>
/// Миграции к этому моменту применены: <see cref="DatabaseMigrator"/> регистрируется в AddInfrastructure раньше.
public sealed class DemoSeeder(IServiceScopeFactory scopes, IConfiguration config, ILogger<DemoSeeder> logger) : IHostedService
{
    public Task StartAsync(CancellationToken ct)
    {
        // Моки могут подниматься дольше API — сеем в фоне с повторами, не блокируя старт
        if (config.GetValue("Demo:Seed", true))
            _ = Task.Run(() => SeedWithRetriesAsync(CancellationToken.None), CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>Сеет с повторами. Не получилось — пишет в журнал, но не падает.</summary>
    public async Task SeedWithRetriesAsync(CancellationToken ct)
    {
        for (var attempt = 1; attempt <= 15; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<DemoData>().SeedAsync(ct);
                logger.LogInformation("Демо-данные готовы: заявка завода в очереди, доступы и заявки демо-агентов");
                return;
            }
            catch (Exception ex)
            {
                logger.LogInformation("Демо-данные пока не созданы (попытка {Attempt}): {Error}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
