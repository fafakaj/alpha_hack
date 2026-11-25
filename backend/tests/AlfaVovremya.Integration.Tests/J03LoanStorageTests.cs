using AlfaVovremya.Application;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.TestKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>F1 и J3 на настоящем PostgreSQL: очередь по видам, кредит при выдаче, миграции на базе со старыми данными.</summary>
[Collection(PostgresCollection.Name)]
public sealed class J03LoanStorageTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly LoanActor Client = new("Клиент", ActorRole.Client);
    private readonly FixedTimeProvider _clock = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await postgres.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static async Task<T> Do<T>(IServiceProvider services, Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    private static Task<T> Db<T>(IServiceProvider services, Func<AppDbContext, Task<T>> work) => Do(services, s => work(s.GetRequiredService<AppDbContext>()));

    private static async Task RunPipelineAsync(IServiceProvider services)
    {
        var worker = PostgresFixture.CreateWorker(services);
        for (var i = 0; i < 20 && await worker.ProcessBatchAsync(Ct) > 0; i++)
        {
        }
    }

    private static async Task<Guid> DisburseAsync(IServiceProvider services)
    {
        var id = await OutboxWorkerTests.SubmitAsync(services, "coffee", ProductCode.Express, 800_000, 24);
        await RunPipelineAsync(services);
        await Do(services, s => s.GetRequiredService<LoanApplicationService>().AcceptOfferAsync(id, "Клиент", Ct));
        await Do(services, s => s.GetRequiredService<LoanApplicationService>().SignAsync(id, "Клиент", Ct));
        await RunPipelineAsync(services);
        return id;
    }

    // ---------- Кредит при выдаче ----------

    [Fact]
    // verifies: J3-R1 J3-R5
    public async Task Disbursement_creates_one_loan_with_schedule_of_the_offer()
    {
        await using var services = postgres.CreateServices(_clock);
        var id = await DisburseAsync(services);
        // Повтор шага выдачи: кредит по-прежнему один
        await Db(services, db =>
        {
            db.Outbox.Add(new OutboxMessage { SubjectId = id, Step = "Signing", CreatedAt = DateTimeOffset.UtcNow, AvailableAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
            return db.SaveChangesAsync(Ct);
        });
        await RunPipelineAsync(services);

        var application = await OutboxWorkerTests.LoadAsync(services, id);
        var loan = Assert.Single(await Db(services, db => db.Loans.AsNoTracking().ToListAsync(Ct)));
        Assert.Equal(ApplicationStatus.Disbursed, application.Status);
        Assert.Equal((id, application.Decision!.Offer!.Amount, LoanStatus.Active), (loan.ApplicationId, loan.PrincipalOutstanding, loan.Status));
        Assert.Equal(24, loan.Schedule.Count);
        Assert.Equal(application.Decision.Offer.MonthlyPayment, loan.NextPayment!.Total);
        Assert.Equal(BankDay.Of(_clock.GetUtcNow()), loan.OpenedOn);
        Assert.True(loan.Number >= 1001);
        Assert.Empty(loan.Reconcile());
    }

    [Fact]
    public async Task Days_and_payments_survive_saving()
    {
        await using var services = postgres.CreateServices(_clock);
        await DisburseAsync(services);
        await Db(services, async db =>
        {
            var loan = await db.Loans.SingleAsync(Ct);
            for (var i = 0; i < 40; i++) loan.ProcessDay(loan.BusinessDate.AddDays(1), _clock.GetUtcNow());
            return await db.SaveChangesAsync(Ct);
        });
        var overdue = await Db(services, db => db.Loans.AsNoTracking().SingleAsync(Ct));
        Assert.Equal(LoanStatus.Overdue, overdue.Status);
        Assert.Empty(overdue.Reconcile());

        await Db(services, async db =>
        {
            var loan = await db.Loans.SingleAsync(Ct);
            loan.Pay(loan.DueNow, Client, _clock.GetUtcNow(), "k1");
            return await db.SaveChangesAsync(Ct);
        });
        var paid = await Db(services, db => db.Loans.AsNoTracking().SingleAsync(Ct));
        Assert.Equal((LoanStatus.Active, 0), (paid.Status, paid.DaysPastDue));
        Assert.Empty(paid.Reconcile());
    }

    [Fact]
    public async Task Two_simultaneous_payments_do_not_both_pass()
    {
        await using var services = postgres.CreateServices(_clock);
        await DisburseAsync(services);
        await using var a = services.CreateAsyncScope();
        await using var b = services.CreateAsyncScope();
        var (dbA, dbB) = (a.ServiceProvider.GetRequiredService<AppDbContext>(), b.ServiceProvider.GetRequiredService<AppDbContext>());
        var (loanA, loanB) = (await dbA.Loans.SingleAsync(Ct), await dbB.Loans.SingleAsync(Ct));
        loanA.Pay(1_000, Client, _clock.GetUtcNow(), "same");
        loanB.Pay(1_000, Client, _clock.GetUtcNow(), "same");
        await dbA.SaveChangesAsync(Ct);
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => dbB.SaveChangesAsync(Ct));
        Assert.Equal(1_000, (await Db(services, db => db.Loans.AsNoTracking().SingleAsync(Ct))).AdvanceBalance);
    }

    [Fact]
    public async Task Deleting_the_application_deletes_its_loan()
    {
        await using var services = postgres.CreateServices(_clock);
        await DisburseAsync(services);
        await Db(services, db => db.Applications.ExecuteDeleteAsync(Ct)); // как сброс демо-стенда
        Assert.Equal(0, await Db(services, db => db.Loans.CountAsync(Ct)));
    }

    [Fact]
    // verifies: J3-R2
    public async Task Backfill_creates_loans_for_old_disbursements_once()
    {
        await using var services = postgres.CreateServices(_clock);
        var id = await DisburseAsync(services);
        var issued = await Db(services, db => db.Loans.AsNoTracking().SingleAsync(Ct));
        var originalSchedule = issued.Schedule.OrderBy(p => p.DueOn).Select(p => (p.DueOn, p.Total)).ToArray();
        await Db(services, db => db.Loans.ExecuteDeleteAsync(Ct)); // как база, где выдача была до появления кредитов
        _clock.Now += TimeSpan.FromDays(10);

        Assert.Equal(1, await Do(services, s => ActivatorUtilities.CreateInstance<LoanBackfill>(s).RunAsync(Ct)));
        Assert.Equal(0, await Do(services, s => ActivatorUtilities.CreateInstance<LoanBackfill>(s).RunAsync(Ct)));
        var loan = await Db(services, db => db.Loans.AsNoTracking().SingleAsync(Ct));
        Assert.Equal(id, loan.ApplicationId);
        Assert.Equal(originalSchedule, loan.Schedule.OrderBy(p => p.DueOn).Select(p => (p.DueOn, p.Total)).ToArray());
        Assert.Equal(issued.PrincipalOutstanding, loan.PrincipalOutstanding);
        // Дата — из журнала заявки, а не день переноса
        Assert.Equal(BankDay.Of(_clock.GetUtcNow()).AddDays(-10), loan.OpenedOn);
    }

    // ---------- Миграции ----------

    [Fact]
    public async Task Queue_migration_keeps_old_messages_and_rolls_back()
    {
        await using var services = postgres.CreateServices(_clock, database: "migration_" + Guid.NewGuid().ToString("N")[..8]);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrator = db.GetService<IMigrator>();
        var before = db.Database.GetMigrations().ToList();
        var previous = before[before.FindIndex(m => m.EndsWith("_OutboxKinds", StringComparison.Ordinal)) - 1];

        // База финала до F1: шаг заявки ждёт в очереди
        await migrator.MigrateAsync(previous, Ct);
        var subject = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""INSERT INTO outbox_messages ("ApplicationId", "Type", "Step", "CreatedAt", "AvailableAt", "Attempts") VALUES ({subject}, 'PipelineStep', 'Validation', now(), now(), 0)""", Ct);
        await migrator.MigrateAsync(cancellationToken: Ct);

        var message = await db.Outbox.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((OutboxKind.Pipeline, subject, "Validation"), (message.Kind, message.SubjectId, message.Step));
        // Старое сообщение берёт обработчик конвейера
        Assert.Equal(message.Id, Assert.Single(await PostgresFixture.CreateWorker(services).LeaseAsync(Ct)).Id);

        // Откат: шаги заявок остаются, чужие виды прежний код принял бы за заявки — они удаляются
        db.Outbox.Add(new OutboxMessage { Kind = OutboxKind.LoanDay, SubjectId = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow, AvailableAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(Ct);
        await migrator.MigrateAsync(previous, Ct);
        var left = await db.Database.SqlQuery<string>($"""SELECT "Type" || ':' || "ApplicationId" AS "Value" FROM outbox_messages""").ToListAsync(Ct);
        Assert.Equal([$"PipelineStep:{subject}"], left);
    }

    // ---------- F1: виды сообщений ----------

    [Fact]
    public async Task Each_kind_goes_to_its_handler_and_kind_without_handler_waits()
    {
        var seen = new List<OutboxWork>();
        await using var services = postgres.CreateServices(_clock, configure: s => Replace(s, _ => new Probe(w => { seen.Add(w); return Task.FromResult(StepResult.Finished); })));
        var (scan, sweep) = (await AddAsync(services, OutboxKind.OfferScan), await AddAsync(services, OutboxKind.DocumentSweep));
        var worker = PostgresFixture.CreateWorker(services);

        Assert.Equal(0, await worker.ProcessBatchAsync(Ct)); // конвейер чужие виды не берёт
        Assert.Equal(1, await worker.ProcessBatchAsync(Ct, OutboxKind.OfferScan));

        Assert.Equal([scan], seen.Select(w => w.SubjectId));
        var left = await Db(services, db => db.Outbox.AsNoTracking().Where(m => m.ProcessedAt == null).Select(m => m.SubjectId).ToListAsync(Ct));
        Assert.Equal([sweep], left);
    }

    [Fact]
    public async Task Slow_or_failing_kind_does_not_stop_the_pipeline()
    {
        var stuck = new TaskCompletionSource<StepResult>();
        await using var services = postgres.CreateServices(_clock, o => o.PollIntervalMs = 20, configure: s => Replace(s, _ => new Probe(_ => stuck.Task)));
        await AddAsync(services, OutboxKind.OfferScan);
        var id = await OutboxWorkerTests.SubmitAsync(services, "coffee", ProductCode.Express, 800_000, 24);

        var worker = PostgresFixture.CreateWorker(services);
        await worker.StartAsync(Ct);
        try
        {
            for (var i = 0; i < 200 && (await OutboxWorkerTests.LoadAsync(services, id)).Status != ApplicationStatus.Approved; i++) await Task.Delay(50, Ct);
            Assert.Equal(ApplicationStatus.Approved, (await OutboxWorkerTests.LoadAsync(services, id)).Status);
        }
        finally
        {
            // Отпускаем в любом случае: иначе остановка worker ждала бы зависший скан вечно
            stuck.TrySetException(new InvalidOperationException("скан упал"));
            await worker.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task Exhausted_retries_call_dead_letter_of_the_same_handler()
    {
        var dead = new List<Guid>();
        await using var services = postgres.CreateServices(_clock, o => o.MaxAttempts = 1,
            configure: s => Replace(s, _ => new Probe(_ => Task.FromResult(StepResult.RetryLater), dead.Add)));
        var scan = await AddAsync(services, OutboxKind.OfferScan);
        await PostgresFixture.CreateWorker(services).ProcessBatchAsync(Ct, OutboxKind.OfferScan);
        Assert.Equal([scan], dead);
    }

    private static Task<Guid> AddAsync(IServiceProvider services, OutboxKind kind) => Db(services, async db =>
    {
        var subject = Guid.NewGuid();
        db.Outbox.Add(new OutboxMessage { Kind = kind, SubjectId = subject, CreatedAt = DateTimeOffset.UtcNow, AvailableAt = DateTimeOffset.UtcNow.AddSeconds(-1) });
        await db.SaveChangesAsync(Ct);
        return subject;
    });

    /// <summary>Вместо настоящего обработчика предложений — пробник; уборка файлов остаётся без обработчика.</summary>
    private static void Replace(IServiceCollection services, Func<IServiceProvider, IOutboxHandler> probe)
    {
        foreach (var real in services.Where(d => d.ServiceType == typeof(IOutboxHandler) && d.ImplementationType?.Name is "OfferScanHandler" or "DocumentSweepHandler").ToList()) services.Remove(real);
        services.AddScoped(probe);
    }

    private sealed class Probe(Func<OutboxWork, Task<StepResult>> handle, Action<Guid>? dead = null) : IOutboxHandler
    {
        public OutboxKind Kind => OutboxKind.OfferScan;
        public Task<StepResult> HandleAsync(OutboxWork work, CancellationToken ct) => handle(work);

        public Task DeadLetteredAsync(OutboxWork work, bool sourceUnavailable, CancellationToken ct)
        {
            dead?.Invoke(work.SubjectId);
            return Task.CompletedTask;
        }
    }
}
