using AlfaVovremya.Application;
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
        var older = await InsertOldAsync(db, "Submitted", _clock.GetUtcNow());
        var newer = await InsertOldAsync(db, "Submitted", _clock.GetUtcNow().AddMinutes(1));

        await migrator.MigrateAsync(cancellationToken: ct);

        var applications = await db.Applications.AsNoTracking().ToListAsync(ct);
        Assert.Equal(ApplicationStatus.Cancelled, applications.Single(a => a.Id == older).Status);
        Assert.Equal(ApplicationStatus.Submitted, applications.Single(a => a.Id == newer).Status);
        Assert.Contains(applications.Single(a => a.Id == older).History, h => h.Actor == "Миграция" && h.To == ApplicationStatus.Cancelled);
    }

    [Fact]
    // verifies: J15-R5
    public async Task Agent_channel_migration_keeps_applications_of_previous_version()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = postgres.CreateServices(_clock, database: "migration_" + Guid.NewGuid().ToString("N")[..8]);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();

        // База отбора: заявка есть, агентского канала ещё нет
        await migrator.MigrateAsync(migrations[migrations.FindIndex(m => m.EndsWith("_AgentChannel", StringComparison.Ordinal)) - 1], ct);
        var id = await InsertOldAsync(db, "ManualReview", _clock.GetUtcNow());
        foreach (var actor in new[] { "Клиент (назвался: Анна)", "Конвейер", "Андеррайтер Е. Волкова" })
            await db.Database.ExecuteSqlAsync($"""INSERT INTO application_history ("ApplicationId", "At", "To", "Actor") VALUES ({id}, {_clock.GetUtcNow()}, 'ManualReview', {actor})""", ct);

        await migrator.MigrateAsync(cancellationToken: ct);

        var application = await db.Applications.AsNoTracking().SingleAsync(a => a.Id == id, ct);
        Assert.Equal(ApplicationChannel.Direct, application.Channel);
        Assert.Equal(application.CreatedAt, application.SubmittedAt);
        Assert.Equal([ActorRole.Client, ActorRole.Underwriter, ActorRole.System], application.History.Select(h => h.Role!.Value).Order());
        Assert.Single(await scope.ServiceProvider.GetRequiredService<ILoanApplicationRepository>().ListAsync(null, 10, ct));

        // Откат к прежней версии тоже проходит
        await migrator.MigrateAsync(migrations[migrations.FindIndex(m => m.EndsWith("_AgentChannel", StringComparison.Ordinal)) - 1], ct);
    }

    /// <summary>Заявка в схеме прежней версии — SQL, а не моделью: новых колонок там ещё нет.</summary>
    private static async Task<Guid> InsertOldAsync(AppDbContext db, string status, DateTimeOffset at)
    {
        var id = Guid.CreateVersion7(at);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO loan_applications ("Id", "CompanyInn", "Product", "Amount", "TermMonths", "Purpose", "Collateral", "Umbrella", "Source", "Status", "CreatedAt", "UpdatedAt", "EnrichmentAttempts",
                "Consents_CreditBureau", "Consents_PersonalData", "Consents_TaxData")
            VALUES ({id}, {SeedPersonas.Get("coffee").Inn}, 'Overdraft', 450000, 12, 'Тест', false, false, 'Manual', {status}, {at}, {at}, 0, true, true, true)
            """);
        return id;
    }

    [Fact]
    // verifies: J17-R1 J18-R4
    public async Task Agent_cabinet_keeps_existing_results_and_transfers_pending_revision_work()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = postgres.CreateServices(_clock, database: "migration_" + Guid.NewGuid().ToString("N")[..8]);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261125114608_OutboxTrace", ct);
        var now = _clock.GetUtcNow();
        var draftId = await InsertOldAsync(db, "Draft", now);
        var previousCheck = Guid.NewGuid();
        var aiAction = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            UPDATE loan_applications SET "Channel"='Agent', "DraftRevision"=2 WHERE "Id"={draftId};
            INSERT INTO draft_checks ("Id","ApplicationId","Revision","Gate","Status","Message","StartedAt","FinishedAt","Attempt")
            VALUES ({previousCheck},{draftId},1,'DocsReady','Passed','Документ приложен',{now},{now},1);
            INSERT INTO outbox_messages ("Kind","SubjectId","Step","CreatedAt","AvailableAt","Attempts")
            VALUES ('DraftCheck',{draftId},'2',{now},{now},0);
            INSERT INTO ai_actions ("Id","At","Role","ActorId","CompanyInn","Request","Tool","Level","Input","Status","DecidedAt")
            VALUES ({aiAction},{now},'Agent','agent-1','165552601875','Сохранить','CreateDraft',3,'null','Confirmed',{now});
            """, ct);
        await migrator.MigrateAsync(cancellationToken: ct);

        var original = await db.DraftChecks.AsNoTracking().SingleAsync(c => c.Id == previousCheck, ct);
        Assert.Equal(("DOCS_READY", "Документ приложен", 1), (original.Gate, original.Message, original.Attempt));
        var current = await db.DraftChecks.Where(c => c.ApplicationId == draftId && c.Revision == 2).Select(c => c.Id).ToListAsync(ct);
        Assert.Equal(8, current.Count);
        Assert.Equal(current.Count, await db.Outbox.CountAsync(m => current.Contains(m.SubjectId) && m.ProcessedAt == null, ct));
        Assert.False(await db.Outbox.AnyAsync(m => m.SubjectId == draftId && m.ProcessedAt == null, ct));
        Assert.Equal(now, (await db.AiActions.AsNoTracking().SingleAsync(a => a.Id == aiAction, ct)).ConfirmedAt);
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
}
