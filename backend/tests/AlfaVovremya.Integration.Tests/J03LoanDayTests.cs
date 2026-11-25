using AlfaVovremya.Application.Lending;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>J3, F2: дни кредита из очереди и платёж клиента на настоящем PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
public sealed class J03LoanDayTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Inn = "165552601875";
    private readonly FixedTimeProvider _clock = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await postgres.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static async Task<T> With<T>(IServiceProvider services, Func<LoanService, Task<T>> work)
    {
        await using var scope = services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<LoanService>());
    }

    private async Task<Guid> LoanAsync(IServiceProvider services)
    {
        var id = await OutboxWorkerTests.SubmitAsync(services, "coffee", ProductCode.Express, 1_200_000, 12);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var payment = Finance.AnnuityPayment(1_200_000, 0.24m, 12);
        var loan = Loan.Open(id, Inn, ProductCode.Express, null, new Offer(1_200_000, 12, 0.24m, payment, payment * 12 - 1_200_000), _clock.GetUtcNow());
        db.Loans.Add(loan);
        await db.SaveChangesAsync(Ct);
        return loan.Id;
    }

    private static Task<int> RunAsync(IServiceProvider services) => PostgresFixture.CreateWorker(services).ProcessBatchAsync(Ct, OutboxKind.LoanDay);

    [Fact]
    public async Task J3_calendar_catches_up_once_without_simulated_payments()
    {
        await using var services = postgres.CreateServices(_clock);
        var id = await LoanAsync(services);
        var job = ActivatorUtilities.CreateInstance<LoanCalendar>(services);
        _clock.Now = _clock.Now.AddMonths(1).AddDays(1);
        Assert.Equal(1, (await Task.WhenAll(job.RunAsync(Ct), job.RunAsync(Ct))).Sum());
        Assert.Equal(1, await RunAsync(services));
        var loan = await With(services, s => s.GetAsync(id, Ct));
        Assert.Equal(BankDay.Of(_clock.GetUtcNow()), loan.BusinessDate);
        Assert.Equal(LoanStatus.Overdue, loan.Status);
        Assert.DoesNotContain(loan.Operations, o => o.Kind == LoanOperationKind.Payment);
        Assert.Empty(loan.Reconcile());
        Assert.Equal(0, await job.RunAsync(Ct));
    }

    [Theory]
    [InlineData(PaymentBehaviour.Pay, LoanStatus.Active, 0)]
    [InlineData(PaymentBehaviour.Miss, LoanStatus.Overdue, 30)]
    [InlineData(PaymentBehaviour.Partial, LoanStatus.Active, 0)] // вторая половина закрыла остаток первого платежа: сначала гасится просроченное
    public async Task Two_months_by_behaviour(PaymentBehaviour behaviour, LoanStatus status, int daysPastDue)
    {
        await using var services = postgres.CreateServices(_clock);
        var id = await LoanAsync(services);
        await With(services, s => s.AdvanceAsync(id, null, 2, behaviour, Ct));
        Assert.Equal(1, await RunAsync(services));

        var loan = await With(services, s => s.GetAsync(id, Ct));
        Assert.Equal((status, loan.OpenedOn.AddMonths(2)), (loan.Status, loan.BusinessDate));
        Assert.Equal(daysPastDue, loan.DaysPastDue);
        Assert.Empty(loan.Reconcile());
    }

    [Fact]
    public async Task Repeated_and_parallel_days_are_processed_once()
    {
        await using var services = postgres.CreateServices(_clock);
        var id = await LoanAsync(services);
        var days = await With(services, s => s.AdvanceAsync(id, null, 1, PaymentBehaviour.Pay, Ct));
        await With(services, s => s.AdvanceAsync(id, null, 1, PaymentBehaviour.Pay, Ct)); // двойное нажатие
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => With(services, s => s.ProcessDaysAsync(id, days, Ct))));
        Assert.Equal(2, await RunAsync(services));

        var loan = await With(services, s => s.GetAsync(id, Ct));
        Assert.Equal(days.Until, loan.BusinessDate);
        Assert.Single(loan.Operations, o => o.Kind == LoanOperationKind.Payment);
        Assert.Empty(loan.Reconcile());
    }

    [Fact]
    public async Task Payment_and_days_at_the_same_time_both_pass()
    {
        await using var services = postgres.CreateServices(_clock);
        var id = await LoanAsync(services);
        var days = await With(services, s => s.AdvanceAsync(id, null, 1, PaymentBehaviour.Miss, Ct));
        await Task.WhenAll(
            With(services, s => s.ProcessDaysAsync(id, days, Ct)),
            With(services, async s => (await s.PayAsync(Inn, id, 1_000, "Клиент", "k", Ct)).Version > 0));

        var loan = await With(services, s => s.GetAsync(id, Ct));
        Assert.Equal((days.Until, 1_000m), (loan.BusinessDate, loan.Operations.Where(o => o.Kind == LoanOperationKind.Payment).Sum(o => o.Amount)));
        Assert.Empty(loan.Reconcile());
    }

    [Fact]
    public async Task Payment_needs_key_belongs_to_owner_and_is_not_repeated()
    {
        await using var services = postgres.CreateServices(_clock);
        var id = await LoanAsync(services);
        await Assert.ThrowsAsync<DomainException>(() => With(services, s => s.PayAsync(Inn, id, 1_000, "Клиент", null, Ct)));
        await Assert.ThrowsAsync<AlfaVovremya.Application.NotFoundException>(() => With(services, s => s.PayAsync("5260913900", id, 1_000, "Клиент", "k", Ct)));
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => With(services, s => s.PayAsync(Inn, id, 1_000, "Клиент", "k", Ct))));
        Assert.Equal(1_000, (await With(services, s => s.GetAsync(id, Ct))).AdvanceBalance);
    }
}
