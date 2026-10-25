using AlfaVovremya.Application.Applications;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.TestKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>Аренда сообщений outbox на настоящем PostgreSQL: SKIP LOCKED, истечение аренды, полный проход конвейера.</summary>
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

        _clock.Now += TimeSpan.FromSeconds(61);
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
    public async Task Worker_moves_application_from_submit_to_decision_on_real_database()
    {
        await using var services = postgres.CreateServices(_clock, o => o.Concurrency = 2);
        var coffee = await SubmitAsync(services, "coffee", ProductCode.Overdraft, 450_000, 12);
        var factory = await SubmitAsync(services, "factory", ProductCode.Secured, 60_000_000, 120);
        var worker = PostgresFixture.CreateWorker(services);

        for (var i = 0; i < 10 && await worker.ProcessBatchAsync(CancellationToken.None) > 0; i++)
        {
        }

        Assert.Equal(ApplicationStatus.Approved, (await LoadAsync(services, coffee)).Status);
        Assert.Equal(ApplicationStatus.ManualReview, (await LoadAsync(services, factory)).Status);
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
            if (await worker.ProcessBatchAsync(TestContext.Current.CancellationToken) == 0) _clock.Now += TimeSpan.FromSeconds(31);
            failures = (await LoadAsync(services, id)).EnrichmentAttempts;
        }
        var waiting = await LoadAsync(services, id);
        Assert.Equal(ApplicationStatus.Enrichment, waiting.Status);
        Assert.Equal([EnrichmentSources.Bureau], waiting.PartialSnapshot!.Missing);

        gateway.BureauDown = false;
        _clock.Now += TimeSpan.FromSeconds(31);
        for (var i = 0; i < 5; i++) await worker.ProcessBatchAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ApplicationStatus.Approved, (await LoadAsync(services, id)).Status);
        Assert.Equal(1, gateway.Calls(EnrichmentSources.Registry));
        Assert.Equal(3, gateway.Calls(EnrichmentSources.Bureau));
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
            if (await worker.ProcessBatchAsync(TestContext.Current.CancellationToken) == 0) _clock.Now += TimeSpan.FromSeconds(31);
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
            db.Outbox.Add(new OutboxMessage { ApplicationId = id, Step = nameof(ApplicationStatus.Submitted), CreatedAt = _clock.GetUtcNow(), AvailableAt = _clock.GetUtcNow() });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        var before = (await LoadAsync(services, id)).History.Count;
        var duplicate = Assert.Single(await worker.LeaseAsync(CancellationToken.None), m => m.Step == nameof(ApplicationStatus.Submitted));
        await worker.ProcessAsync(duplicate, CancellationToken.None);

        var application = await LoadAsync(services, id);
        Assert.Equal(ApplicationStatus.Validation, application.Status);
        Assert.Equal(before, application.History.Count);
    }

    private async Task<List<Guid>> AddMessagesAsync(IServiceProvider services, int count)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var messages = Enumerable.Range(0, count)
            .Select(_ => new OutboxMessage { ApplicationId = Guid.NewGuid(), CreatedAt = _clock.GetUtcNow(), AvailableAt = _clock.GetUtcNow() })
            .ToList();
        db.Outbox.AddRange(messages);
        await db.SaveChangesAsync();
        return messages.Select(m => m.ApplicationId).ToList();
    }

    private static async Task<List<Guid>> LeaseAllAsync(Infrastructure.Pipeline.OutboxWorker worker)
    {
        var leased = new List<Guid>();
        while (await worker.LeaseAsync(CancellationToken.None) is { Count: > 0 } batch)
            leased.AddRange(batch.Select(m => m.ApplicationId));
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
}
