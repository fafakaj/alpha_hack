using AlfaVovremya.Application;
using AlfaVovremya.Application.Feed;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using AlfaVovremya.TestKit;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Integration.Tests;

/// <summary>Хранилище заявок на настоящем PostgreSQL: xmin-блокировка, outbox в той же транзакции, идемпотентность.</summary>
[Collection(PostgresCollection.Name)]
public sealed class RepositoryTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly FixedTimeProvider _clock = new();

    public async ValueTask InitializeAsync() => await postgres.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task J10_R8_feed_event_retention_keeps_recent_rows_and_defaults_to_report()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = DateTimeOffset.UtcNow;
        await using var services = postgres.CreateServices(_clock);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var expired = new FeedEvent("test-company", "test-card", FeedEventKind.Click, null, now.AddDays(-366));
        var recent = new FeedEvent("test-company", "test-card", FeedEventKind.Click, null, now.AddDays(-364));
        db.AddRange(expired, recent);
        await db.SaveChangesAsync(ct);
        var report = await ActivatorUtilities.CreateInstance<DataRetentionJob>(services).RunAsync(ct);
        Assert.Equal(1, report.Single(line => line.Data == "события ленты").Rows);
        Assert.Equal(2, await db.Set<FeedEvent>().CountAsync(ct));
        await using var delete = postgres.CreateServices(_clock, settings: new Dictionary<string, string?> { ["Retention:Delete"] = "true" });
        await ActivatorUtilities.CreateInstance<DataRetentionJob>(delete).RunAsync(ct);
        Assert.Equal(recent.Id, await db.Set<FeedEvent>().Select(e => e.Id).SingleAsync(ct));
    }

    [Fact]
    public async Task Submit_writes_application_history_and_outbox_message_together()
    {
        await using var services = postgres.CreateServices(_clock);
        var id = await OutboxWorkerTests.SubmitAsync(services, "coffee", ProductCode.Overdraft, 450_000, 12);

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var application = await db.Applications.SingleAsync(a => a.Id == id, TestContext.Current.CancellationToken);
        Assert.Equal(ApplicationStatus.Submitted, application.Status);
        Assert.True(application.Number >= 1001);
        Assert.Single(application.History);
        var message = Assert.Single(await db.Outbox.ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(id, message.SubjectId);
        Assert.Equal(nameof(ApplicationStatus.Submitted), message.Step);
    }

    [Fact]
    public async Task Concurrent_change_of_same_application_fails_with_version_conflict()
    {
        await using var services = postgres.CreateServices(_clock);
        var id = await OutboxWorkerTests.SubmitAsync(services, "coffee", ProductCode.Overdraft, 450_000, 12);

        await using var client = services.CreateAsyncScope();
        await using var pipeline = services.CreateAsyncScope();
        var clientRepository = client.ServiceProvider.GetRequiredService<ILoanApplicationRepository>();
        var pipelineRepository = pipeline.ServiceProvider.GetRequiredService<ILoanApplicationRepository>();
        var byClient = (await clientRepository.FindAsync(id, CancellationToken.None))!;
        var byPipeline = (await pipelineRepository.FindAsync(id, CancellationToken.None))!;

        byClient.Cancel("Клиент", _clock.GetUtcNow());
        await clientRepository.SaveChangesAsync(CancellationToken.None);

        // Конвейер прочитал заявку до отмены: его запись по старой версии (xmin) отклоняется
        byPipeline.StartValidation(_clock.GetUtcNow());
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => pipelineRepository.SaveChangesAsync(CancellationToken.None));
        Assert.Equal(ApplicationStatus.Cancelled, (await OutboxWorkerTests.LoadAsync(services, id)).Status);
    }

    [Fact]
    public async Task Parallel_submissions_without_key_cannot_create_two_open_applications_for_one_product()
    {
        await using var services = postgres.CreateServices(_clock);

        // Двойной клик без Idempotency-Key: обе подачи проходят проверку дублей до того, как другая сохранилась
        var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            try
            {
                return (Id: (Guid?)await OutboxWorkerTests.SubmitAsync(services, "coffee", ProductCode.Overdraft, 450_000, 12), Error: (string?)null);
            }
            catch (DomainException ex)
            {
                return (Id: null, Error: ex.Message);
            }
        }));

        var created = Assert.Single(attempts, a => a.Id is not null);
        var number = (await OutboxWorkerTests.LoadAsync(services, created.Id!.Value)).Number;
        Assert.All(attempts.Where(a => a.Id is null), a => Assert.Contains($"A-{number}", a.Error));
        await using var scope = services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().Applications.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Parallel_submissions_with_same_idempotency_key_create_one_application()
    {
        var log = new LevelLog();
        await using var services = postgres.CreateServices(_clock, configure: s => s.AddSingleton<ILoggerProvider>(log));

        var ids = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            OutboxWorkerTests.SubmitAsync(services, "coffee", ProductCode.Overdraft, 450_000, 12, key: "double-click")));

        Assert.Single(ids.Distinct());
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.Applications.CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, await db.Outbox.CountAsync(TestContext.Current.CancellationToken));
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Error); // гонка двойного клика — не ошибка
    }

    /// <summary>
    /// Повтор с тем же Idempotency-Key — штатный случай (клиент получает ту же заявку): в логе нет ошибки 23505
    /// от EF. Нарушение другого ограничения — по-прежнему Error.
    /// </summary>
    [Fact]
    public async Task Repeated_idempotency_key_logs_no_error_other_violations_still_do()
    {
        var log = new LevelLog();
        await using var services = postgres.CreateServices(_clock, configure: s => s.AddSingleton<ILoggerProvider>(log));
        await SaveAsync(services, Submit("double-click"));

        await Assert.ThrowsAsync<DuplicateRequestException>(() => SaveAsync(services, Submit("double-click")));

        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Error);

        // Та же компания и продукт без ключа — уникальный индекс открытой заявки, это не двойной клик с ключом
        await Assert.ThrowsAsync<OpenApplicationExistsException>(() => SaveAsync(services, Submit(null)));
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Error && e.Text.Contains(AppDbContext.OpenApplicationIndex));
    }

    private static async Task SaveAsync(IServiceProvider services, LoanApplication application)
    {
        await using var scope = services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ILoanApplicationRepository>();
        repository.Add(application);
        await repository.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private LoanApplication Submit(string? key) => LoanApplication.Submit(
        new Inn(SeedPersonas.Get("coffee").Inn), ProductCode.Overdraft, 450_000, 12, "Тест", false, false,
        new ConsentSet(true, true, true), ApplicationSource.Manual, "Клиент", key, _clock.GetUtcNow());

    private sealed class LevelLog : ILoggerProvider
    {
        public ConcurrentQueue<(string Category, LogLevel Level, string Text)> Entries { get; } = new();
        public ILogger CreateLogger(string category) => new Logger(category, Entries);
        public void Dispose() { }

        private sealed class Logger(string category, ConcurrentQueue<(string, LogLevel, string)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => level >= LogLevel.Information;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(level)) entries.Enqueue((category, level, $"{formatter(state, ex)} {ex}"));
            }
        }
    }
}
