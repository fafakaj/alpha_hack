using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlfaVovremya.Application.Tests;

/// <summary>J3-R15…R17: лимиты, стоп-фактор и прогноз смотрят на настоящий кредит, а не на заявку.</summary>
public class J03LinksTests
{
    private readonly FixedTimeProvider _clock = new();
    private readonly InMemoryApplicationRepository _repository = new();
    private readonly LoanApplicationService _service;
    private readonly PipelineProcessor _pipeline;
    private readonly CompanyInsightsService _insights;
    private static readonly string Inn = SeedPersonas.Get("coffee").Inn;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public J03LinksTests()
    {
        var gateway = new FakeBorrowerGateway(_clock);
        _service = new LoanApplicationService(_repository, gateway, new DocumentPolicy(), _clock, loans: _repository.Loans);
        _pipeline = new PipelineProcessor(_repository, gateway, new DecisionEngine(), _clock, NullLogger<PipelineProcessor>.Instance, _repository.Loans);
        _insights = new CompanyInsightsService(gateway, new CashflowForecaster(), new DecisionEngine(), _clock, _repository, loans: _repository.Loans);
    }

    private async Task<LoanApplication> SubmitAsync(ProductCode product, decimal amount, int term)
    {
        var app = await _service.SubmitAsync(Inn, new SubmitApplicationCommand(product, amount, term, "Тест", false, false, new ConsentSet(true, true, true), ApplicationSource.Manual), "Клиент", null, Ct);
        await RunAsync(app.Id);
        return app;
    }

    private async Task RunAsync(Guid id)
    {
        for (var i = 0; i < 10 && await _pipeline.AdvanceAsync(id, Ct) is StepResult.Advanced; i++)
        {
        }
    }

    private async Task<Loan> DisburseAsync(ProductCode product, decimal amount, int term)
    {
        var app = await SubmitAsync(product, amount, term);
        await _service.AcceptOfferAsync(app.Id, "Клиент", Ct);
        await _service.SignAsync(app.Id, "Клиент", Ct);
        await RunAsync(app.Id);
        return (await _repository.Loans.ListByCompanyAsync(Inn, Ct)).Single(l => l.ApplicationId == app.Id);
    }

    private void Advance(Loan loan, int months, PaymentBehaviour behaviour) =>
        LoanSimulation.Run(loan, LoanSimulation.AfterMonths(loan, months), behaviour, _clock.GetUtcNow());

    private async Task<IReadOnlyList<BankExposure>> ExposuresAsync() => await OwnExposures.LoadAsync(_repository, Inn, null, _clock.GetUtcNow(), Ct, _repository.Loans);

    [Fact]
    public async Task J2_R9_exposure_reserves_undrawn_tranche_until_its_cancellation()
    {
        var inn = SeedPersonas.Get("logistics").Inn;
        var app = await _service.SubmitAsync(inn,
            new SubmitApplicationCommand(ProductCode.Growth, 25_000_000, 36, "Открытие новой точки", false, false,
                new ConsentSet(true, true, true), ApplicationSource.Manual, Tranches:
                [new PlannedTranche(1, 12_000_000, 0, "Покупка", "Договор"), new PlannedTranche(2, 13_000_000, 12, "Монтаж", "Акт")]),
            "Клиент", null, Ct);
        await RunAsync(app.Id);
        await _service.AcceptOfferAsync(app.Id, "Клиент", Ct);
        await _service.SignAsync(app.Id, "Клиент", Ct);
        await RunAsync(app.Id);
        var loan = Assert.Single(await _repository.Loans.ListByCompanyAsync(inn, Ct));
        var now = _clock.GetUtcNow();
        BankExposure Exposure() => Assert.Single(OwnExposures.From([app], now, loans: [loan]));
        decimal StressedPayment(decimal amount) => CreditPolicy.DebtService(ProductCatalog.Get(app.Product), app.Request, amount, app.Decision!.Offer!.TermMonths);

        Assert.True(loan.UndrawnAmount > 0);
        Assert.Equal(loan.PrincipalOutstanding + loan.UndrawnAmount, loan.ApprovedAmount);
        Assert.Equal((loan.ApprovedAmount, StressedPayment(loan.ApprovedAmount)), (Exposure().Amount, Exposure().MonthlyPayment));
        loan.CancelTranche(2, now);
        Assert.Equal(0, loan.UndrawnAmount);
        Assert.Equal((loan.PrincipalOutstanding, StressedPayment(loan.PrincipalOutstanding)), (Exposure().Amount, Exposure().MonthlyPayment));
    }

    [Fact]
    // verifies: J3-R15
    public async Task R15_exposure_is_the_remaining_debt_and_closed_loan_is_none()
    {
        var loan = await DisburseAsync(ProductCode.Express, 800_000, 24);
        Assert.Equal(800_000, Assert.Single(await ExposuresAsync()).Amount);
        Advance(loan, 6, PaymentBehaviour.Pay);
        var half = Assert.Single(await ExposuresAsync());
        Assert.Equal((loan.PrincipalOutstanding, 0), (half.Amount, half.DaysPastDue));
        Assert.True(half.Amount < 800_000);
        Advance(loan, 18, PaymentBehaviour.Pay);
        Assert.Equal(LoanStatus.Closed, loan.Status);
        Assert.Empty(await ExposuresAsync());
    }

    [Fact]
    // verifies: J16-R4
    // verifies: J3-R15
    public async Task R15_new_overdraft_is_allowed_only_after_the_previous_one_is_closed()
    {
        var loan = await DisburseAsync(ProductCode.Overdraft, 450_000, 12);
        Advance(loan, 11, PaymentBehaviour.Pay);
        // Плата внесена, но лимит действует до конца срока: обязательство — весь лимит
        Assert.Equal(450_000, Assert.Single(await ExposuresAsync()).Amount);
        await Assert.ThrowsAsync<DomainException>(() => SubmitAsync(ProductCode.Overdraft, 450_000, 12));
        Advance(loan, 1, PaymentBehaviour.Pay);
        Assert.Equal(LoanStatus.Closed, loan.Status);
        Assert.Equal(ApplicationStatus.Approved, (await SubmitAsync(ProductCode.Overdraft, 450_000, 12)).Status);
    }

    [Fact]
    // verifies: J3-R16
    public async Task R16_overdue_refuses_new_application_and_offers_until_it_is_paid()
    {
        var loan = await DisburseAsync(ProductCode.Express, 800_000, 24);
        var request = new LoanRequest(ProductCode.Growth, 1_500_000, 24, false, false);
        Assert.Empty((await _insights.SimulateAsync(Inn, request, Ct)).StopFactors);
        LoanSimulation.Run(loan, loan.OpenedOn.AddMonths(1).AddDays(5), PaymentBehaviour.Miss, _clock.GetUtcNow());

        var refused = await SubmitAsync(ProductCode.Growth, 1_500_000, 24);
        Assert.Equal(ApplicationStatus.Rejected, refused.Status);
        Assert.Contains(refused.Decision!.StopFactors, s => s.Contains("5 дн."));
        Assert.Contains(refused.Decision.Advice, a => a.Contains("Мои кредиты"));
        Assert.Null((await _insights.GetCashflowAsync(Inn, Ct)).Offer);

        loan.Pay(loan.DueNow, new LoanActor("Клиент", ActorRole.Client), _clock.GetUtcNow());
        Assert.Empty((await _insights.SimulateAsync(Inn, request, Ct)).StopFactors);
    }

    [Fact]
    // verifies: J3-R17
    public async Task R17_forecast_follows_the_loan_through_time()
    {
        var loan = await DisburseAsync(ProductCode.Express, 800_000, 24);
        var number = $"К-{loan.Number}";
        async Task<IReadOnlyList<(int Day, string Name, decimal Amount)>> Payments() =>
            (await _insights.GetCashflowAsync(Inn, Ct)).Forecast.Forecast
                .SelectMany((p, i) => p.Outflows.Where(o => o.Name.EndsWith(number)).Select(o => (i + 1, o.Name, o.Amount))).ToList();
        var first = (await Payments())[0];
        Assert.Equal((loan.OpenedOn.AddMonths(1).DayNumber - loan.OpenedOn.DayNumber, loan.NextPayment!.Total), (first.Day, first.Amount));

        // Через 1 месяц с платежом дата кредита ушла вперёд, прогноз — нет: следующий платёж снова через месяц
        Advance(loan, 1, PaymentBehaviour.Pay);
        var next = (await Payments())[0];
        Assert.Equal(loan.OpenedOn.AddMonths(2).DayNumber - loan.BusinessDate.DayNumber, next.Day);

        // Пропустил: просрочка с пенями — деньги, которые нужны уже завтра
        Advance(loan, 1, PaymentBehaviour.Miss);
        LoanSimulation.Run(loan, loan.BusinessDate.AddDays(3), PaymentBehaviour.Miss, _clock.GetUtcNow());
        var overdue = (await Payments())[0];
        Assert.Equal((1, $"Просрочка по кредиту {number}", loan.DueNow), overdue);
    }

    [Fact]
    // verifies: J3-R17
    public async Task R17_paid_money_leaves_the_account_once()
    {
        var before = (await _insights.GetCashflowAsync(Inn, Ct)).Forecast;
        var loan = await DisburseAsync(ProductCode.Express, 800_000, 24);
        // Аванс: ушёл со счёта сегодня, из будущих платежей вычтен — к концу горизонта остаток тот же
        var issued = (await _insights.GetCashflowAsync(Inn, Ct)).Forecast;
        loan.Pay(10_000, new LoanActor("Клиент", ActorRole.Client), _clock.GetUtcNow());
        var paid = (await _insights.GetCashflowAsync(Inn, Ct)).Forecast;
        Assert.Equal(before.Forecast[0].Balance + 800_000, issued.Forecast[0].Balance);
        Assert.Equal(issued.Forecast[0].Balance - 10_000, paid.Forecast[0].Balance);
        Assert.Equal(issued.Forecast[^1].Balance, paid.Forecast[^1].Balance);
    }
}
