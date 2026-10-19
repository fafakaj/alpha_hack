using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Application.Companies;

/// <summary>Предложение радара: овердрафт на сумму разрыва с запасом, но не больше одобряемого лимита.</summary>
public sealed record RadarOffer(ProductCode Product, decimal Amount, bool CoversGap, Decision Decision);

public sealed record CashflowInsight(CashflowForecast Forecast, RadarOffer? Offer);

public sealed record CompanyProfile(CompanyRegistration Registration, int BusinessAgeMonths, bool BankSeesTurnover, decimal AverageMonthlyTurnover);

/// <summary>Данные для кабинета: профиль компании (автозаполнение), прогноз денежного потока (радар) и симулятор.</summary>
public sealed class CompanyInsightsService(IBorrowerDataGateway gateway, CashflowForecaster forecaster, DecisionEngine engine, TimeProvider clock)
{
    public Task<IReadOnlyList<CompanySummary>> ListDemoCompaniesAsync(CancellationToken ct) => gateway.ListDemoCompaniesAsync(ct);

    public async Task<CompanyProfile> GetProfileAsync(string inn, CancellationToken ct)
    {
        var registration = await FindAsync(inn, ct);
        var account = await gateway.GetAccountProfileAsync(registration.Inn, ct);
        var forecast = forecaster.Build(registration.Inn, registration.Industry, account, Today());
        return new CompanyProfile(registration, Finance.MonthsBetween(registration.RegisteredAt, Today()), account.HasStatements, Math.Round(forecast.AverageMonthlyTurnover));
    }

    public async Task<CashflowInsight> GetCashflowAsync(string inn, CancellationToken ct)
    {
        var registration = await FindAsync(inn, ct);
        var account = await gateway.GetAccountProfileAsync(registration.Inn, ct);
        var forecast = forecaster.Build(registration.Inn, registration.Industry, account, Today());
        if (forecast.Gap is not { DaysAhead: <= RadarHorizonDays } gap) return new CashflowInsight(forecast, null);

        var overdraft = ProductCatalog.Get(ProductCode.Overdraft);
        var snapshot = await gateway.CollectAsync(registration.Inn, BureauRequestKind.Soft, ct);
        var wanted = Math.Clamp(gap.SuggestedLimit, overdraft.MinAmount, overdraft.MaxAmount);
        var decision = engine.Decide(snapshot, new LoanRequest(ProductCode.Overdraft, wanted, overdraft.MaxTerm, false, false), Today());
        if (decision.Outcome == Outcome.CounterOffer)
        {
            wanted = decision.Limit;
            decision = engine.Decide(snapshot, new LoanRequest(ProductCode.Overdraft, wanted, overdraft.MaxTerm, false, false), Today());
        }
        return decision.Outcome == Outcome.Rejected
            ? new CashflowInsight(forecast, null)
            : new CashflowInsight(forecast, new RadarOffer(ProductCode.Overdraft, wanted, wanted >= gap.Amount, decision));
    }

    /// <summary>Радар показывает предложение, только если разрыв ближе месяца.</summary>
    public const int RadarHorizonDays = 30;

    /// <summary>Симулятор «а что если»: тот же движок решений, мягкий запрос в БКИ, ничего не сохраняется.</summary>
    public async Task<Decision> SimulateAsync(string inn, LoanRequest request, CancellationToken ct)
    {
        var registration = await FindAsync(inn, ct);
        var snapshot = await gateway.CollectAsync(registration.Inn, BureauRequestKind.Soft, ct);
        return engine.Decide(snapshot, request, Today());
    }

    private async Task<CompanyRegistration> FindAsync(string inn, CancellationToken ct) =>
        await gateway.FindRegistrationAsync(new Inn(inn).Value, ct) ?? throw new NotFoundException($"Компания с ИНН {inn} не найдена");

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
}
