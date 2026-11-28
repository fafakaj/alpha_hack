using System.Data.Common;
using AlfaVovremya.Application;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using AlfaVovremya.TestKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AlfaVovremya.Integration.Tests;

/// <summary>
/// Аренда сообщений outbox на настоящем PostgreSQL: SKIP LOCKED, истечение аренды, полный проход конвейера.
/// Сроки аренды и пауз worker считает по часам БД, поэтому «прошло время» в тестах — сдвиг сроков в таблице (<see cref="ElapseAsync"/>).
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class OutboxWorkerTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly FixedTimeProvider _clock = new();

    public async ValueTask InitializeAsync() => await postgres.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Two_workers_never_lease_the_same_message()
    {
        await using var services = postgres.CreateServices(_clock, o => o.BatchSize = 3);
        var ids = await AddMessagesAsync(services, 40);
        var first = PostgresFixture.CreateWorker(services);
        var second = PostgresFixture.CreateWorker(services);

        var leased = await Task.WhenAll(LeaseAllAsync(first), LeaseAllAsync(second));

        Assert.Empty(leased[0].Intersect(leased[1]));
        Assert.Equal(ids.Order(), leased[0].Concat(leased[1]).Order());
        Assert.NotEmpty(leased[0]);
        Assert.NotEmpty(leased[1]);
    }

    [Fact]
    public async Task Expired_lease_is_picked_up_by_another_instance_and_old_owner_cannot_mark_it()
    {
        await using var services = postgres.CreateServices(_clock, o => o.LeaseSeconds = 60);
        await AddMessagesAsync(services, 1);
        var crashed = PostgresFixture.CreateWorker(services);
        var healthy = PostgresFixture.CreateWorker(services);

        var lost = Assert.Single(await crashed.LeaseAsync(CancellationToken.None));
        Assert.Empty(await healthy.LeaseAsync(CancellationToken.None)); // аренда ещё действует

        await ElapseAsync(services, TimeSpan.FromSeconds(61));
        var taken = Assert.Single(await healthy.LeaseAsync(CancellationToken.None));
        Assert.Equal(lost.Id, taken.Id);
        Assert.Equal(2, taken.Attempts);

        // Первый экземпляр «очнулся» и пытается отметить сообщение — аренда уже не его
        await crashed.ProcessAsync(lost, CancellationToken.None);
        var stored = await LoadMessageAsync(services, lost.Id);
        Assert.Null(stored.ProcessedAt);
        Assert.Equal(healthy.InstanceId, stored.LockedBy);

        await healthy.ProcessAsync(taken, CancellationToken.None);
        Assert.NotNull((await LoadMessageAsync(services, lost.Id)).ProcessedAt);
    }

    [Fact]
    public async Task New_step_is_available_by_database_clock_not_by_instance_clock()
    {
        // Часы экземпляра, который принял заявку, спешат на час: шаг всё равно доступен worker-у сразу
        _clock.Now = DateTimeOffset.UtcNow.AddHours(1);
        await using var services = postgres.CreateServices(_clock);
        await SubmitAsync(services, "coffee", ProductCode.Overdraft, 450_000, 12);

        var leased = Assert.Single(await PostgresFixture.CreateWorker(services).LeaseAsync(CancellationToken.None));

        Assert.True(leased.AvailableAt < DateTimeOffset.UtcNow.AddMinutes(1), $"AvailableAt {leased.AvailableAt:O} — по часам экземпляра");
    }

    [Fact]
    public async Task Worker_moves_application_from_submit_to_decision_on_real_database()
    {
        await using var services = postgres.CreateServices(_clock, o => o.Concurrency = 2);
        var coffee = await SubmitAsync(services, "coffee", ProductCode.Overdraft, 450_000, 12);
        var factory = await SubmitAsync(services, "factory", ProductCode.Secured, 55_000_000, 120);
        var worker = PostgresFixture.CreateWorker(services);

        for (var i = 0; i < 10 && await worker.ProcessBatchAsync(CancellationToken.None) > 0; i++)
        {
        }

        Assert.Equal(ApplicationStatus.Approved, (await LoadAsync(services, coffee)).Status);
        Assert.Equal(ApplicationStatus.ManualReview, (await LoadAsync(services, factory)).Status);
        var scans = await worker.ProcessBatchAsync(CancellationToken.None, AlfaVovremya.Application.Pipeline.OutboxKind.OfferScan);
        Assert.Equal(2, scans);
        await using var scope = services.CreateAsyncScope();
        var outbox = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Outbox.ToListAsync(TestContext.Current.CancellationToken);
        Assert.All(outbox, m => Assert.NotNull(m.ProcessedAt));
        Assert.All(outbox, m => Assert.Null(m.LockedUntil));
    }

    [Fact]
    public async Task Enrichment_retry_keeps_partial_snapshot_in_database_and_asks_only_failed_source()
    {
        var gateway = new FakeBorrowerGateway(_clock) { BureauDown = true };
        await using var services = postgres.CreateServices(_clock, gateway: gateway);
        var id = await SubmitAsync(services, "coffee", ProductCode.Overdraft, 450_000, 12);
        var worker = PostgresFixture.CreateWorker(services);

        // SUBMITTED → VALIDATION → ENRICHMENT, затем две неудачи БКИ: сообщение откладывается с паузой
        for (var failures = 0; failures < 2;)
        {
            if (await worker.ProcessBatchAsync(TestContext.Current.CancellationToken) == 0) await ElapseAsync(services, TimeSpan.FromSeconds(31));
            failures = (await LoadAsync(services, id)).EnrichmentAttempts;
        }
        var waiting = await LoadAsync(services, id);
        Assert.Equal(ApplicationStatus.Enrichment, waiting.Status);
        Assert.Equal([EnrichmentSources.Bureau], waiting.PartialSnapshot!.Missing);

        gateway.BureauDown = false;
        await ElapseAsync(services, TimeSpan.FromSeconds(31));
        for (var i = 0; i < 5; i++) await worker.ProcessBatchAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ApplicationStatus.Approved, (await LoadAsync(services, id)).Status);
        Assert.Equal(1, gateway.Calls(EnrichmentSources.Registry));
        Assert.Equal(3, gateway.Calls(EnrichmentSources.Bureau));
        // Шаг в итоге выполнен: ошибка прошлых попыток не остаётся — иначе сообщение выглядело бы как dead letter
        Assert.All(await LoadOutboxAsync(services), m => Assert.Null(m.LastError));
    }

    [Fact]
    public async Task Dead_letter_marks_application_for_analyst_and_retry_resumes_pipeline()
    {
        var gateway = new FakeBorrowerGateway(_clock) { BureauDown = true };
        await using var services = postgres.CreateServices(_clock, o => o.MaxAttempts = 3, gateway);
        var id = await SubmitAsync(services, "coffee", ProductCode.Overdraft, 450_000, 12);
        var worker = PostgresFixture.CreateWorker(services);

        for (var i = 0; i < 10; i++)
        {
            if (await worker.ProcessBatchAsync(TestContext.Current.CancellationToken) == 0) await ElapseAsync(services, TimeSpan.FromSeconds(31));
        }

        var stalled = await LoadAsync(services, id);
        Assert.Equal(ApplicationStatus.Enrichment, stalled.Status);
        Assert.Equal("БКИ не отвечает", stalled.StallReason);
        Assert.Equal(3, stalled.EnrichmentAttempts); // повторы ограничены MaxAttempts, а не бесконечны
        Assert.Contains(stalled.History, h => h.Note == stalled.StallMessage);
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var deadLetter = await db.Outbox.SingleAsync(m => m.Step == nameof(ApplicationStatus.Enrichment), TestContext.Current.CancellationToken);
            Assert.NotNull(deadLetter.ProcessedAt);
            Assert.Equal("Внешний источник недоступен", deadLetter.LastError);
            var attention = await scope.ServiceProvider.GetRequiredService<LoanApplicationService>().ListStalledAsync(TestContext.Current.CancellationToken);
            Assert.Equal(id, Assert.Single(attention).Id);
        }

        gateway.BureauDown = false;
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<LoanApplicationService>().RetryPipelineAsync(id, "Андеррайтер Иванова", TestContext.Current.CancellationToken);
        for (var i = 0; i < 5; i++) await worker.ProcessBatchAsync(TestContext.Current.CancellationToken);

        var resumed = await LoadAsync(services, id);
        Assert.Equal(ApplicationStatus.Approved, resumed.Status);
        Assert.Null(resumed.StalledAt);
        Assert.Equal(1, gateway.Calls(EnrichmentSources.Registry));
    }

    [Fact]
    public async Task Message_for_status_already_passed_is_skipped()
    {
        await using var services = postgres.CreateServices(_clock);
        var id = await SubmitAsync(services, "coffee", ProductCode.Overdraft, 450_000, 12);
        var worker = PostgresFixture.CreateWorker(services);
        await worker.ProcessBatchAsync(CancellationToken.None); // SUBMITTED → VALIDATION

        // Дубль уже обработанного шага (например, после истёкшей аренды) не двигает заявку повторно
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Outbox.Add(new OutboxMessage { SubjectId = id, Step = nameof(ApplicationStatus.Submitted), CreatedAt = _clock.GetUtcNow(), AvailableAt = _clock.GetUtcNow() });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        var before = (await LoadAsync(services, id)).History.Count;
        var duplicate = Assert.Single(await worker.LeaseAsync(CancellationToken.None), m => m.Step == nameof(ApplicationStatus.Submitted));
        await worker.ProcessAsync(duplicate, CancellationToken.None);

        var application = await LoadAsync(services, id);
        Assert.Equal(ApplicationStatus.Validation, application.Status);
        Assert.Equal(before, application.History.Count);
    }

    [Fact]
    public async Task Lease_follows_database_clock_not_instance_clock()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var lagging = postgres.CreateServices(new FixedTimeProvider(DateTimeOffset.UtcNow.AddHours(-1)), o => o.LeaseSeconds = 60);
        await using var rushing = postgres.CreateServices(new FixedTimeProvider(DateTimeOffset.UtcNow.AddMinutes(2)), o => o.LeaseSeconds = 60);
        var message = new OutboxMessage { SubjectId = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow, AvailableAt = DateTimeOffset.UtcNow.AddSeconds(-1) };
        await using (var scope = lagging.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Outbox.Add(message);
            await db.SaveChangesAsync(ct);
        }

        // Часы экземпляра отстают на час, но по часам БД сообщение уже доступно
        var before = DateTimeOffset.UtcNow;
        var taken = Assert.Single(await PostgresFixture.CreateWorker(lagging).LeaseAsync(ct));
        var after = DateTimeOffset.UtcNow;
        Assert.InRange(taken.LockedUntil!.Value, before.AddSeconds(59), after.AddSeconds(61));

        // Часы другого экземпляра спешат на 2 минуты, но аренда по часам БД ещё действует — чужое не забирает
        Assert.Empty(await PostgresFixture.CreateWorker(rushing).LeaseAsync(ct));
    }

    [Fact]
    public async Task Concurrency_conflict_does_not_spend_attempt()
    {
        var conflicts = new ConflictSwitch();
        await using var services = postgres.CreateServices(_clock, o => o.MaxAttempts = 1, configure: s => s.Replace(ServiceDescriptor.Scoped<ILoanApplicationRepository>(
            sp => new ConflictingRepository(ActivatorUtilities.CreateInstance<EfLoanApplicationRepository>(sp), conflicts))));
        var id = await SubmitAsync(services, "coffee", ProductCode.Overdraft, 450_000, 12);
        var worker = PostgresFixture.CreateWorker(services);

        // Пока шаг шёл, заявку изменил клиент: сохранение шага упало на проверке xmin
        conflicts.Pending = 1;
        Assert.Equal(1, await worker.ProcessBatchAsync(TestContext.Current.CancellationToken));

        var released = await LoadMessageAsync(services, (await LoadOutboxAsync(services)).Single().Id);
        Assert.Equal(0, released.Attempts); // при MaxAttempts = 1 расход попытки увёл бы заявку в dead letter
        Assert.Null(released.ProcessedAt);
        Assert.Null(released.LockedUntil);

        Assert.Equal(1, await worker.ProcessBatchAsync(TestContext.Current.CancellationToken));
        var application = await LoadAsync(services, id);
        Assert.Equal(ApplicationStatus.Validation, application.Status);
        Assert.Null(application.StalledAt);
    }

    [Fact]
    public async Task Failed_mark_does_not_stop_the_rest_of_the_batch()
    {
        var failure = new FailFirstCompletion();
        await using var services = postgres.CreateServices(_clock, o => o.Concurrency = 1,
            configure: s => s.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(failure)));
        await AddMessagesAsync(services, 3);
        var worker = PostgresFixture.CreateWorker(services);

        Assert.Equal(3, await worker.ProcessBatchAsync(TestContext.Current.CancellationToken));

        var outbox = await LoadOutboxAsync(services);
        Assert.Equal(1, failure.Failed);
        Assert.Equal(2, outbox.Count(m => m.ProcessedAt is not null));
        // Отметка первого не записалась: аренда остаётся и истечёт — тогда сообщение возьмут снова
        var unmarked = Assert.Single(outbox, m => m.ProcessedAt is null);
        Assert.Equal(outbox.Min(m => m.Id), unmarked.Id);
        Assert.Equal(worker.InstanceId, unmarked.LockedBy);
    }

    [Fact]
    public async Task Cleaner_removes_processed_messages_older_than_retention_by_database_clock()
    {
        var ct = TestContext.Current.CancellationToken;
        _clock.Now = DateTimeOffset.UtcNow.AddDays(-30); // часы экземпляра отстают — возраст считает БД
        await using var services = postgres.CreateServices(_clock);
        var now = DateTimeOffset.UtcNow;
        OutboxMessage Message(int createdDaysAgo, int? processedDaysAgo, string? error = null) => new()
        {
            SubjectId = Guid.NewGuid(),
            CreatedAt = now.AddDays(-createdDaysAgo),
            AvailableAt = now.AddDays(-createdDaysAgo),
            ProcessedAt = processedDaysAgo is { } days ? now.AddDays(-days) : null,
            LastError = error,
        };
        var old = Message(9, 8);
        var recent = Message(6, 6);
        var pending = Message(30, null);
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Outbox.AddRange(old, recent, pending);
            await db.SaveChangesAsync(ct);
        }

        Assert.Equal(1, await ActivatorUtilities.CreateInstance<OutboxCleaner>(services).CleanupAsync(ct));

        Assert.Equal([recent.Id, pending.Id], (await LoadOutboxAsync(services)).Select(m => m.Id).Order());
    }

    [Fact]
    public async Task Dead_letter_older_than_retention_stays()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = postgres.CreateServices(_clock);
        var now = DateTimeOffset.UtcNow;
        // Dead letter — след ошибки для разбора: обработано (повторы исчерпаны) и с причиной
        var deadLetter = new OutboxMessage
        {
            SubjectId = Guid.NewGuid(),
            CreatedAt = now.AddDays(-40),
            AvailableAt = now.AddDays(-40),
            ProcessedAt = now.AddDays(-30),
            LastError = "Внешний источник недоступен",
        };
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Outbox.Add(deadLetter);
            await db.SaveChangesAsync(ct);
        }

        Assert.Equal(0, await ActivatorUtilities.CreateInstance<OutboxCleaner>(services).CleanupAsync(ct));

        Assert.Equal([deadLetter.Id], (await LoadOutboxAsync(services)).Select(m => m.Id));
    }

    /// <summary>
    /// Прошло время: часы приложения и сроки в outbox. Аренду и паузы worker сравнивает с now() БД,
    /// поэтому вместо часов БД сдвигаем сами сроки в прошлое.
    /// </summary>
    private async Task ElapseAsync(IServiceProvider services, TimeSpan time)
    {
        _clock.Now += time;
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlAsync(
            $"""UPDATE outbox_messages SET "AvailableAt" = "AvailableAt" - {time}, "LockedUntil" = "LockedUntil" - {time}""");
    }

    private static async Task<List<OutboxMessage>> LoadOutboxAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Outbox.AsNoTracking().OrderBy(m => m.Id).ToListAsync();
    }

    private async Task<List<Guid>> AddMessagesAsync(IServiceProvider services, int count)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var messages = Enumerable.Range(0, count)
            .Select(_ => new OutboxMessage { SubjectId = Guid.NewGuid(), CreatedAt = _clock.GetUtcNow(), AvailableAt = _clock.GetUtcNow() })
            .ToList();
        db.Outbox.AddRange(messages);
        await db.SaveChangesAsync();
        return messages.Select(m => m.SubjectId).ToList();
    }

    private static async Task<List<Guid>> LeaseAllAsync(OutboxWorker worker)
    {
        var leased = new List<Guid>();
        while (await worker.LeaseAsync(CancellationToken.None) is { Count: > 0 } batch)
            leased.AddRange(batch.Select(m => m.SubjectId));
        return leased;
    }

    private static async Task<OutboxMessage> LoadMessageAsync(IServiceProvider services, long id)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Outbox.AsNoTracking().SingleAsync(m => m.Id == id);
    }

    internal static async Task<Guid> SubmitAsync(IServiceProvider services, string persona, ProductCode product, decimal amount, int term, string? key = null)
    {
        await using var scope = services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<LoanApplicationService>();
        var application = await service.SubmitAsync(
            SeedPersonas.Get(persona).Inn,
            new SubmitApplicationCommand(product, amount, term, "Тест", product == ProductCode.Secured, false, new ConsentSet(true, true, true), ApplicationSource.Manual,
                product == ProductCode.Secured ? SeedPersonas.FactoryPledge : null),
            "Клиент", key, CancellationToken.None);
        return application.Id;
    }

    internal static async Task<LoanApplication> LoadAsync(IServiceProvider services, Guid id)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Applications.AsNoTracking().SingleAsync(a => a.Id == id);
    }

    private sealed class ConflictSwitch
    {
        public int Pending;
    }

    /// <summary>Репозиторий, у которого следующее сохранение падает на проверке версии (xmin), как при одновременной правке.</summary>
    private sealed class ConflictingRepository(ILoanApplicationRepository inner, ConflictSwitch conflicts) : ILoanApplicationRepository
    {
        public Task<LoanApplication?> FindAsync(Guid id, CancellationToken ct) => inner.FindAsync(id, ct);
        public Task<LoanApplication?> FindByIdempotencyKeyAsync(string companyInn, string key, CancellationToken ct) => inner.FindByIdempotencyKeyAsync(companyInn, key, ct);
        public Task<IReadOnlyList<LoanApplication>> ListByCompanyAsync(string companyInn, CancellationToken ct) => inner.ListByCompanyAsync(companyInn, ct);
        public Task<IReadOnlyList<LoanApplication>> ListAgentChannelAsync(int limit, CancellationToken ct) => inner.ListAgentChannelAsync(limit, ct);
        public Task<IReadOnlyList<LoanApplication>> ListByAgentAsync(string agentId, CancellationToken ct) => inner.ListByAgentAsync(agentId, ct);
        public Task<IReadOnlyList<LoanApplication>> ListAsync(ApplicationStatus? status, int limit, CancellationToken ct) => inner.ListAsync(status, limit, ct);
        public Task<IReadOnlyList<LoanApplication>> ListStalledAsync(int limit, CancellationToken ct) => inner.ListStalledAsync(limit, ct);
        public void Add(LoanApplication application) => inner.Add(application);

        public Task SaveChangesAsync(CancellationToken ct) =>
            Interlocked.Exchange(ref conflicts.Pending, 0) == 1
                ? throw new DbUpdateConcurrencyException("Заявку одновременно изменили")
                : inner.SaveChangesAsync(ct);
    }

    /// <summary>Первая отметка «обработано» падает, как при обрыве соединения с БД.</summary>
    private sealed class FailFirstCompletion : DbCommandInterceptor
    {
        public int Failed;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("UPDATE", StringComparison.Ordinal) &&
                command.CommandText.Contains("\"ProcessedAt\" = ") && Interlocked.CompareExchange(ref Failed, 1, 0) == 0)
                throw new InvalidOperationException("Соединение с БД разорвано");
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
