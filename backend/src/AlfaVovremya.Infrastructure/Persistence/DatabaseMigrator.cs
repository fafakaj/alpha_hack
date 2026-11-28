using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AlfaVovremya.Infrastructure.Persistence;

/// <summary>
/// Применяет миграции при старте (включается Database:MigrateOnStartup). Регистрируется раньше worker-а конвейера и сидеров:
/// Host запускает hosted services по порядку, поэтому на пустой базе никто не обращается к ещё не созданным таблицам.
/// </summary>
public sealed class DatabaseMigrator(IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (scope.ServiceProvider.GetService<S3StateSession>() is { } objects)
        {
            await objects.InitializeAsync(scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<PipelineOptions>>(), ct);
            return;
        }
        // Без этого EF на пустой базе сначала читает несуществующую __EFMigrationsHistory и пишет в лог fail со стектрейсом
        await db.GetService<IHistoryRepository>().CreateIfNotExistsAsync(ct);
        await db.Database.MigrateAsync(ct);
        await ActivatorUtilities.CreateInstance<LoanBackfill>(scope.ServiceProvider).RunAsync(ct);
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
