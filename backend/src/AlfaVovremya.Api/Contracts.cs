using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Feed;
using AlfaVovremya.Application.Recommendations;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Api;

// Контракты API. Доменные объекты наружу не отдаём как есть — только проекции.

public sealed record SubmitApplicationRequest(
    ProductCode Product,
    decimal Amount,
    int TermMonths,
    string Purpose,
    bool Collateral,
    bool Umbrella,
    ConsentsDto Consents,
    ApplicationSource Source = ApplicationSource.Manual,
    decimal? CollateralValue = null);

public sealed record ConsentsDto(bool CreditBureau, bool PersonalData, bool TaxData);

public sealed record RecommendationRequest(string? Text, LoanPurpose? Purpose, decimal? Amount, int? TermMonths, bool? Collateral);

public sealed record SimulationRequest(ProductCode Product, decimal Amount, int TermMonths, bool Collateral, bool Umbrella, decimal? CollateralValue = null);

/// <summary>OfferDigest — отпечаток условий из карточки заявки: клиент подписывает именно то, что видит.</summary>
public sealed record SignRequest(string? OfferDigest);

public sealed record FeedEventsRequest(IReadOnlyList<FeedEvent>? Events);

public sealed record FeedArticleRequest(FeedKind Kind, string? Title, string? Body, string? Source, FeedTargeting? Targeting, bool Active = true, int Priority = 0);

public sealed record FeedActiveRequest(bool Active);

/// <summary>Действующая кредитная политика для фронта и документации: фронт не держит копию порогов.</summary>
public sealed record PolicyDto(
    string Version,
    decimal MinDscr,
    double PdCeiling,
    double LgdUnsecured,
    decimal MaxLtv,
    double UmbrellaCoverage,
    decimal UmbrellaFeeRate,
    decimal ExistingDebtStress,
    int OverdraftZeroBalanceDays,
    IReadOnlyList<CreditProduct> Products)
{
    public static PolicyDto Current
    {
        get
        {
            var c = CreditPolicy.Config;
            return new(c.Version, c.MinDscr, c.PdCeiling, c.Lgd.Unsecured, c.Collateral.MaxLtv, c.Umbrella.Coverage, c.Umbrella.FeeRate, c.ExistingDebtStress, c.Overdraft.ZeroBalanceDays, c.Products);
        }
    }
}

/// <summary>Amount, TermMonths, Rate — условия контроферты или ставка одобрения; не заданы — из автоматической оценки.</summary>
public sealed record UnderwriterDecisionRequest(UnderwriterVerdict Verdict, string? Comment, decimal? Amount = null, int? TermMonths = null, decimal? Rate = null)
{
    public UnderwriterTerms? Terms => Amount is null && TermMonths is null && Rate is null ? null : new(Amount, TermMonths, Rate);
}

public sealed record FaultRequest(string Source, string Mode);

public sealed record ApplicationDto(
    Guid Id,
    string Number,
    string CompanyInn,
    ProductCode Product,
    string ProductName,
    decimal Amount,
    int TermMonths,
    string Purpose,
    bool Collateral,
    bool Umbrella,
    ApplicationSource Source,
    ApplicationStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int EnrichmentAttempts,
    Decision? Decision,
    IReadOnlyList<ApplicationEvent> History,
    IReadOnlyList<DocumentDto> Documents,
    IReadOnlyList<SourceCheckDto> Checks,
    decimal? CollateralValue = null,
    string? OfferDigest = null,
    string? PipelineIssue = null,
    int? StatementMonths = null,
    string? CompanyName = null)
{
    public static ApplicationDto From(LoanApplication a) => new(
        a.Id,
        $"A-{a.Number}",
        a.CompanyInn,
        a.Product,
        ProductCatalog.Get(a.Product).Name,
        a.Amount,
        a.TermMonths,
        a.Purpose,
        a.Collateral,
        a.Umbrella,
        a.Source,
        a.Status,
        a.CreatedAt,
        a.UpdatedAt,
        a.EnrichmentAttempts,
        a.Decision,
        a.History.OrderBy(h => h.At).ToList(),
        a.Documents.Select(d => new DocumentDto(d.Id, d.FileName, d.Kind, d.SizeBytes, d.UploadedAt, d.Sha256)).ToList(),
        a.Snapshot is null ? [] : SourceCheckDto.From(a.Snapshot, a.HasBankStatement),
        a.CollateralValue,
        a.Status is ApplicationStatus.Approved or ApplicationStatus.CounterOffer or ApplicationStatus.OfferAccepted && a.Decision?.Offer is not null ? a.OfferDigest() : null,
        a.IsInPipeline ? a.PipelineIssue : null,
        a.StatementProfile?.StatementMonths,
        a.Snapshot?.Registration.Name);
}

/// <summary>
/// Что конвейер узнал из каждого источника — коротко и по-человечески, для трекера клиента.
/// Это сведения о самой компании клиента, на их получение он дал согласия при подаче.
/// </summary>
public sealed record SourceCheckDto(string Source, string Result, bool Ok)
{
    public static IReadOnlyList<SourceCheckDto> From(EnrichmentSnapshot s, bool statementUploaded)
    {
        var r = s.Registration;
        var f = s.Flags;
        var b = s.Bureau;
        return
        [
            new(r.Form == "ИП" ? "ЕГРИП" : "ЕГРЮЛ",
                r.Status == RegistryStatus.Active ? $"Действует с {r.RegisteredAt:dd.MM.yyyy}, ОКВЭД {r.Okved.Split(' ')[0]}" : "Компания в стадии ликвидации",
                r.Status == RegistryStatus.Active),
            new("ФНС «Прозрачный бизнес»",
                f.MassAddress || f.TaxDebt ? string.Join(", ", new[] { f.MassAddress ? "адрес массовой регистрации" : null, f.TaxDebt ? "есть налоговая задолженность" : null }.OfType<string>()) : "Налоговых долгов и признаков риска нет",
                !f.MassAddress && !f.TaxDebt),
            new("ЕФРСБ и ФНС о счетах",
                f.Bankrupt ? "Есть сведения о банкротстве" : f.AccountsSuspended ? "Операции по счетам приостановлены" : "Банкротства и блокировок счетов нет",
                !f.Bankrupt && !f.AccountsSuspended),
            new("ФССП",
                f.EnforcementDebt > 0 ? $"Исполнительные производства на {f.EnforcementDebt:N0} ₽" : "Исполнительных производств нет",
                f.EnforcementDebt == 0),
            new(r.Form == "ИП" ? "ФНС: декларация ИП" : "ГИР БО",
                s.Statements.RevenueLastYear > 0 ? $"Выручка за год {s.Statements.RevenueLastYear / 1_000_000m:0.#} млн ₽" : "Отчётности ещё нет — бизнес молодой",
                s.Statements.RevenueLastYear > 0),
            new("Бюро кредитных историй",
                b.OverdueNow ? "Есть текущая просрочка"
                : (b.Loans.Count == 0 ? "Действующих кредитов нет" : $"Кредитов: {b.Loans.Count}, платежи {b.MonthlyPayments:N0} ₽/мес")
                  + (b.Overdue30Last12m > 0 ? $", просрочек 30+ за год: {b.Overdue30Last12m}" : ", просрочек нет"),
                !b.OverdueNow && b.Overdue30Last12m == 0),
            new("Обороты по счёту",
                s.Account.HasStatements || statementUploaded
                    ? $"В среднем {s.Account.AvgDailyIncome * 30.4m / 1000m:N0} тыс. ₽ поступлений в месяц" + (s.Account.Source == AccountDataSource.Statement ? $" (по выписке за {s.Account.StatementMonths} мес.)" : "")
                    : "Счёт в другом банке — нужна выписка",
                s.Account.HasStatements || statementUploaded),
            new("Реестр МСП",
                s.Sme is null ? "Не проверялся" : s.Sme.Included ? $"В реестре, категория: {SmeCategory(s.Sme.Category)}" : "Нет в реестре — госпрограммы недоступны",
                s.Sme?.Included == true),
        ];
    }

    private static string SmeCategory(string category) => category switch
    {
        "micro" => "микропредприятие",
        "small" => "малое предприятие",
        "medium" => "среднее предприятие",
        _ => category,
    };
}

/// <summary>Для бэк-офиса — плюс снимок данных из источников (на каких данных принято решение).</summary>
public sealed record BackofficeApplicationDto(ApplicationDto Application, EnrichmentSnapshot? Snapshot);

public sealed record DocumentDto(Guid Id, string FileName, DocumentKind Kind, long SizeBytes, DateTimeOffset UploadedAt, string? Sha256);

/// <summary>Профиль для кабинета: реестр, срок бизнеса, видит ли банк обороты, средний оборот и остаток на счёте сегодня.</summary>
public sealed record CompanyProfileDto(CompanyRegistration Registration, int BusinessAgeMonths, bool BankSeesTurnover, decimal AverageMonthlyTurnover, decimal BalanceToday)
{
    public static CompanyProfileDto From(CompanyProfile p) => new(p.Registration, p.BusinessAgeMonths, p.BankSeesTurnover, p.AverageMonthlyTurnover, p.BalanceToday);
}

public sealed record CashflowPointDto(DateOnly Date, decimal Balance, bool IsForecast, IReadOnlyList<string> Payments);

/// <summary>ActiveOverdraft — уже одобренный или выданный лимит: кабинет показывает, что разрыв закрыт им, и радар второй не предлагает.</summary>
public sealed record CashflowDto(decimal AverageMonthlyTurnover, CashGap? Gap, RadarOffer? RadarOffer, BankExposure? ActiveOverdraft, IReadOnlyList<CashflowPointDto> Points)
{
    public static CashflowDto From(CashflowInsight insight) => From(insight.Forecast, insight.Offer, insight.ActiveOverdraft);

    private static CashflowDto From(CashflowForecast f, RadarOffer? offer, BankExposure? activeOverdraft) => new(
        Math.Round(f.AverageMonthlyTurnover),
        f.Gap,
        offer,
        activeOverdraft,
        f.History.Concat(f.Forecast)
            .Select(p => new CashflowPointDto(p.Date, Math.Round(p.Balance), p.IsForecast, p.Outflows.Select(o => $"{o.Name}: −{o.Amount:N0} ₽").ToList()))
            .ToList());
}

public sealed record AssistantRequest(string Message, IReadOnlyList<AlfaVovremya.Application.Ai.ChatTurn>? History);

public sealed record AiStatusDto(bool LlmAvailable, string? Model, string Mode);
