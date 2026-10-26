using System.Collections.Concurrent;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.TestKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Integration.Tests;

/// <summary>Миграции на базе со «старыми» данными — так, как они применятся на уже работающем стенде.</summary>
[Collection(PostgresCollection.Name)]
public sealed class MigrationTests(PostgresFixture postgres)
{
    private readonly FixedTimeProvider _clock = new();

    [Fact]
    public async Task Unique_open_application_index_cancels_older_duplicates_from_before()
    {
        var ct = TestContext.Current.CancellationToken;
        var database = "migration_" + Guid.NewGuid().ToString("N")[..8];
        await using var services = postgres.CreateServices(_clock, database: database);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();

        // База до индекса: у кофейни две открытые заявки на овердрафт (так было возможно при одновременной подаче)
        await migrator.MigrateAsync(migrations[migrations.FindIndex(m => m.EndsWith("_OneOpenApplicationPerProduct", StringComparison.Ordinal)) - 1], ct);
        var older = Submit();
        _clock.Now += TimeSpan.FromMinutes(1);
        var newer = Submit();
        db.Applications.AddRange(older, newer);
        await db.SaveChangesAsync(ct);

        await migrator.MigrateAsync(cancellationToken: ct);

        var applications = await db.Applications.AsNoTracking().ToListAsync(ct);
        Assert.Equal(ApplicationStatus.Cancelled, applications.Single(a => a.Id == older.Id).Status);
        Assert.Equal(ApplicationStatus.Submitted, applications.Single(a => a.Id == newer.Id).Status);
        Assert.Contains(applications.Single(a => a.Id == older.Id).History, h => h.Actor == "Миграция" && h.To == ApplicationStatus.Cancelled);
    }

    [Fact]
    public async Task Worker_on_empty_database_starts_only_after_migrations()
    {
        var ct = TestContext.Current.CancellationToken;
        var errors = new ErrorLog();
        // Первый запуск у жюри: база создана контейнером postgres (POSTGRES_DB), но пуста; worker включён — как в docker compose
        var database = "empty_" + Guid.NewGuid().ToString("N")[..8];
        await using (var connection = new Npgsql.NpgsqlConnection(postgres.ConnectionString))
        {
            await connection.OpenAsync(ct);
            await new Npgsql.NpgsqlCommand($"CREATE DATABASE {database}", connection).ExecuteNonQueryAsync(ct);
        }
        await using var services = postgres.CreateServices(_clock, database: database,
            settings: new Dictionary<string, string?> { ["Pipeline:RunWorker"] = "true", ["Pipeline:PollIntervalMs"] = "50" },
            configure: s => s.AddSingleton<ILoggerProvider>(errors));

        // Host запускает hosted services по порядку регистрации
        var hosted = services.GetServices<IHostedService>().ToList();
        foreach (var service in hosted) await service.StartAsync(ct);
        await Task.Delay(500, ct);
        foreach (var service in Enumerable.Reverse(hosted)) await service.StopAsync(ct);

        Assert.True(errors.Messages.IsEmpty, string.Join("\n---\n", errors.Messages));
        await using var scope = services.CreateAsyncScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.GetPendingMigrationsAsync(ct));
    }

    private sealed class ErrorLog : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string category) => new Logger(category, Messages);
        public void Dispose() { }

        private sealed class Logger(string category, ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => level >= LogLevel.Error;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(level)) messages.Enqueue($"{category}: {formatter(state, ex)} {ex?.Message}");
            }
        }
    }

    private LoanApplication Submit() => LoanApplication.Submit(
        new Inn(SeedPersonas.Get("coffee").Inn), ProductCode.Overdraft, 450_000, 12, "Тест", false, false,
        new ConsentSet(true, true, true), ApplicationSource.Manual, "Клиент", null, _clock.GetUtcNow());
}
