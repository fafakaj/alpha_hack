using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Lending;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Application.Companies;

/// <summary>Предложение радара: овердрафт на сумму разрыва с запасом, но не больше одобряемого лимита.</summary>
public sealed record RadarOffer(ProductCode Product, decimal Amount, bool CoversGap, Decision Decision);

/// <summary>
/// ActiveOverdraft — уже одобренный или выданный овердрафт: радар учитывает его лимит и не предлагает второй.
/// RadarNotice — почему предложения нет, хотя разрыв есть (источник для оценки не ответил).
/// </summary>
public sealed record CashflowInsight(CashflowForecast Forecast, RadarOffer? Offer, BankExposure? ActiveOverdraft = null, string? RadarNotice = null)
{
    /// <summary>
    /// Сколько разрыва закрывает действующий овердрафт. Пусто, если закрывать нечего: нет лимита, нет разрыва
    /// или отток структурный — овердрафт его не лечит (J16, баг 2).
    /// </summary>
    public GapCoverage? Coverage => ActiveOverdraft is { } active && Forecast.Gap is { Structural: false } gap
        ? new GapCoverage(gap.Amount, Math.Min(gap.Amount, active.Amount))
        : null;
}

/// <summary>Разрыв и его часть, которую закрывает лимит.</summary>
public sealed record GapCoverage(decimal Gap, decimal Covered)
{
    public bool Full => Covered >= Gap;
}

public sealed record CompanyProfile(CompanyRegistration Registration, int BusinessAgeMonths, bool BankSeesTurnover, decimal AverageMonthlyTurnover);

/// <summary>Данные для кабинета: профиль компании (автозаполнение), прогноз денежного потока (радар) и симулятор.</summary>
public sealed class CompanyInsightsService(
    IBorrowerDataGateway gateway,
    CashflowForecaster forecaster,
    DecisionEngine engine,
    TimeProvider clock,
    ILoanApplicationRepository? applications = null,
    SoftCheckCache? softChecks = null,
    ILoanRepository? loans = null)
{
    public const string RadarUnavailableNotice =
        "Кредитное бюро сейчас не отвечает, поэтому предложение по разрыву посчитаем позже. Прогноз остатка — по вашему счёту, он актуален.";

    public Task<IReadOnlyList<CompanySummary>> ListDemoCompaniesAsync(CancellationToken ct) => gateway.ListDemoCompaniesAsync(ct);

    public async Task<CompanyProfile> GetProfileAsync(string inn, CancellationToken ct)
    {
        var registration = await FindAsync(inn, ct);
        var account = await gateway.GetAccountProfileAsync(registration.Inn, ct);
        var forecast = forecaster.Build(registration.Inn, registration.Industry, account, Today(), await LoansAsync(registration.Inn, ct));
        return new CompanyProfile(registration, Finance.MonthsBetween(registration.RegisteredAt, Today()), account.HasStatements, Math.Round(forecast.AverageMonthlyTurnover));
    }

    public async Task<CashflowInsight> GetCashflowAsync(string inn, CancellationToken ct)
    {
        var registration = await FindAsync(inn, ct);
        var account = await gateway.GetAccountProfileAsync(registration.Inn, ct);
        var forecast = forecaster.Build(registration.Inn, registration.Industry, account, Today(), await LoansAsync(registration.Inn, ct));
        var exposures = await ExposuresAsync(registration.Inn, ct);
        var activeOverdraft = exposures.FirstOrDefault(e => e.Product == ProductCode.Overdraft && !e.InProgress);
        // Структурный отток овердрафтом не лечится, а при действующем лимите второй не предлагаем
        if (forecast.Gap is not { DaysAhead: <= RadarHorizonDays, Structural: false } gap || activeOverdraft is not null)
            return new CashflowInsight(forecast, null, activeOverdraft);

        var overdraft = ProductCatalog.Get(ProductCode.Overdraft);
        EnrichmentSnapshot snapshot;
        try
        {
            snapshot = softChecks is null
                ? await gateway.CollectAsync(registration.Inn, BureauRequestKind.Soft, ct)
                : await softChecks.GetOrCollectAsync(registration.Inn, () => gateway.CollectAsync(registration.Inn, BureauRequestKind.Soft, ct));
        }
        catch (ExternalSourceUnavailableException)
        {
            // Прогноз строится по счёту и от бюро не зависит: без оценки пропадает только предложение радара
            return new CashflowInsight(forecast, null, null, RadarUnavailableNotice);
        }
        var wanted = Math.Clamp(gap.SuggestedLimit, overdraft.MinAmount, overdraft.MaxAmount);
        var decision = engine.Decide(snapshot, new LoanRequest(ProductCode.Overdraft, wanted, overdraft.MaxTerm, false, false), Today(), exposures);
        if (decision.Outcome == Outcome.CounterOffer)
        {
            wanted = decision.Limit;
            decision = engine.Decide(snapshot, new LoanRequest(ProductCode.Overdraft, wanted, overdraft.MaxTerm, false, false), Today(), exposures);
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
        // Калькулятор принимает те же сумму, срок и залог, что заявка: иначе показал бы одобрение, которое нельзя подать
        var product = ProductCatalog.Get(request.Product);
        product.EnsureTermsAllowed(request.Amount, request.TermMonths);
        product.EnsureCollateralAllowed(request.Collateral, request.Pledge);
        var registration = await FindAsync(inn, ct);
        var snapshot = await gateway.CollectAsync(registration.Inn, BureauRequestKind.Soft, ct);
        var decision = engine.Decide(snapshot, request, Today(), await ExposuresAsync(registration.Inn, ct));
        // Тот же шаг проверки, что в конвейере: без оборотов по счёту решение только предварительное.
        // Отказ по потоку без выписки тоже предварительный — конвейер попросил бы выписку, а не отказал; окончательны только стоп-факторы
        if (snapshot.Account.HasStatements || decision.StopFactors.Count > 0) return decision;
        return decision.Outcome == Outcome.Rejected
            ? decision with { NeedsStatement = true, Advice = [StatementRejectAdvice, .. decision.Advice] }
            : decision with { NeedsStatement = true, Advice = [StatementAdvice, .. decision.Advice] };
    }

    public const string StatementRejectAdvice =
        "Расчёт предварительный: счёт компании в другом банке, и без выписки банк видит только отраслевую оценку потока — по ней платёж не проходит. "
        + "Подайте заявку: попросим выписку за 6 месяцев и решим по фактическим оборотам.";

    public const string StatementAdvice =
        "Расчёт предварительный: счёт компании в другом банке. В заявке попросим выписку за 6 месяцев — решение примем по фактическим оборотам.";

    /// <summary>Кредиты банка: прошлое — по операциям, будущее — по настоящему графику (J3-R17).</summary>
    private async Task<IReadOnlyList<LoanFlow>> LoansAsync(string inn, CancellationToken ct) =>
        loans is null ? [] : [.. (await loans.ListByCompanyAsync(inn, ct)).Select(l => LoanCashflow.Of(l, Today()))];

    private async Task<IReadOnlyList<BankExposure>> ExposuresAsync(string inn, CancellationToken ct) =>
        applications is null ? [] : await OwnExposures.LoadAsync(applications, inn, null, clock.GetUtcNow(), ct, loans);

    /// <summary>Компания по ИНН из реестра: неверный ИНН — 422, нет у источников — 404.</summary>
    public async Task<CompanyRegistration> FindAsync(string inn, CancellationToken ct) =>
        await gateway.FindRegistrationAsync(new Inn(inn).Value, ct) ?? throw new NotFoundException($"Компания с ИНН {inn} не найдена");

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
}
