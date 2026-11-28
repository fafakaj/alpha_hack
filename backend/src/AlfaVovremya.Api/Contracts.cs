using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Recommendations;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Api;

// Контракты API. Доменные объекты наружу не отдаём как есть — только проекции.

public sealed record SubmitApplicationRequest(
    ProductCode Product,
    decimal Amount,
    int TermMonths,
    string? Purpose,
    bool Collateral,
    bool Umbrella,
    ConsentsDto? Consents,
    ApplicationSource Source = ApplicationSource.Manual,
    CollateralType? CollateralType = null,
    decimal? CollateralValue = null,
    IReadOnlyList<PlannedTranche>? Tranches = null,
    TrancheAdviceRecord? TrancheAdvice = null,
    Guid? OfferId = null);

/// <summary>Совет «частями или одной суммой». Plan — если клиент ввёл этапы; Rate пустая — базовая ставка продукта.</summary>
public sealed record TrancheAdviceRequest(ProductCode Product, decimal Amount, int TermMonths, string? Purpose, decimal? Rate = null, IReadOnlyList<PlannedTranche>? Plan = null, bool NeedAllNow = false)
{
    internal IResult Calculate(TimeProvider clock)
    {
        var product = ProductCatalog.Get(Product);
        product.EnsureTermsAllowed(Amount, TermMonths);
        if (Rate is < 0.01m or > 1m) throw new DomainException("Ставка — от 1% до 100%");
        var inputs = new TrancheAdviceInputs(Rate ?? product.BaseRate, DateOnly.FromDateTime(clock.GetLocalNow().DateTime), NeedAllNow, Plan);
        var advice = TrancheAdvisor.Advise(Product, Amount, TermMonths, inputs.Rate, (Purpose ?? "").Trim(),
            inputs.Date, inputs.Plan, inputs.NeedAllNow);
        return advice is null ? Results.NoContent() : Results.Ok(advice with { Inputs = inputs });
    }
}

public sealed record TrancheImpressionRequest(Guid ImpressionId);

public sealed record ConsentsDto(bool CreditBureau, bool PersonalData, bool TaxData);

public sealed record RecommendationRequest(string? Text, LoanPurpose? Purpose, decimal? Amount, int? TermMonths, bool? Collateral);

/// <summary>CollateralType и CollateralValue — вид и оценочная стоимость залога: лимит под залог не больше LTV × стоимость.</summary>
public sealed record SimulationRequest(ProductCode Product, decimal Amount, int TermMonths, bool Collateral, bool Umbrella, CollateralType? CollateralType = null, decimal? CollateralValue = null);

public static class PledgeInput
{
    /// <summary>Вид и стоимость залога приходят парой: одно без другого — ошибка запроса.</summary>
    public static Pledge? From(CollateralType? type, decimal? value) => (type, value) switch
    {
        (null, null) => null,
        ({ } t, { } v) => Pledge.Create(t, v),
        _ => throw new DomainException("Укажите и вид залога (collateralType), и его оценочную стоимость (collateralValue)"),
    };
}

public sealed record ContactRequest(DateTimeOffset ExpectedUpdate, [property: System.Text.Json.Serialization.JsonRequired] ContactAgreement? Agreement);

public sealed record CollateralReviewRequest([property: System.Text.Json.Serialization.JsonRequired] CollateralFinding? Kind, string? Evidence);

/// <summary>Amount, TermMonths, Rate — условия контроферты или ставка одобрения; не заданы — из автоматической оценки.</summary>
public sealed record UnderwriterDecisionRequest(UnderwriterVerdict Verdict, string? Comment, decimal? Amount = null, int? TermMonths = null, decimal? Rate = null, IReadOnlyList<PlannedTranche>? Tranches = null)
{
    public UnderwriterTerms? Terms => Amount is null && TermMonths is null && Rate is null && Tranches is null ? null : new(Amount, TermMonths, Rate, Tranches);
}

/// <summary>Условия контроферты для предпросмотра: те же поля, что в решении; пустое поле — по умолчанию.</summary>
public sealed record DecisionPreviewRequest(decimal? Amount = null, int? TermMonths = null, decimal? Rate = null, IReadOnlyList<PlannedTranche>? Tranches = null);

/// <summary>Inn — сбой только для этой компании; пусто — для всех.</summary>
public sealed record FaultRequest(string Source, string Mode, string? Inn = null);

public sealed record DemoCompanyRequest(string Inn, string Template);

/// <summary>
/// Крупное решение (от 50 млн ₽), предложенное одним аналитиком и ждущее второй подписи. Подтвердить — тот же
/// POST /backoffice/applications/{id}/decision с теми же verdict, amount, termMonths и rate от другого сотрудника.
/// Клиенту — без имени сотрудника и его комментария (ProposedBy и Comment пустые).
/// </summary>
public sealed record PendingDecisionDto(UnderwriterVerdict Verdict, decimal Amount, int TermMonths, decimal? Rate, string? Comment, string? ProposedBy, DateTimeOffset At, IReadOnlyList<PlannedTranche>? Tranches = null);

/// <summary>
/// Паспорт решения. Бэк-офис видит оценку модели целиком; клиент — без внутренней оценки банка
/// (балл, PD, класс риска — он же грейд): вместо них надёжность словами. Пустые поля в JSON не пишутся.
/// </summary>
public sealed record DecisionDto(
    Outcome Outcome,
    string Reliability,
    IReadOnlyList<Reason> Reasons,
    IReadOnlyList<string> StopFactors,
    decimal Limit,
    Offer? Offer,
    IReadOnlyList<string> Advice,
    string PolicyVersion,
    DecisionMaker DecidedBy,
    double Dscr,
    decimal MaxAmountByDscr,
    string ModelVersion,
    IReadOnlyList<AlternativeDto>? Alternatives,
    bool NeedsStatement,
    decimal? MaxAmountByCollateral,
    int? Score = null,
    RiskClass? RiskClass = null,
    double? Pd = null,
    LimitReason? LimitReason = null,
    double? OfferDscr = null,
    double? OfferPd = null,
    LimitBreakdown? Breakdown = null)
{
    public static DecisionDto From(Decision d) => ForClient(d) with
    {
        Score = d.Score,
        RiskClass = d.RiskClass,
        Pd = d.Pd,
        OfferPd = d.OfferPd,
        Alternatives = d.Alternatives?.Select(a => new AlternativeDto(a.Title, a.Offer, a.Umbrella, a.Dscr, a.Pd)).ToList(),
    };

    public static DecisionDto ForClient(Decision d) => new(
        d.Outcome,
        ReliabilityOf(d.RiskClass),
        d.Reasons,
        d.StopFactors,
        d.Limit,
        d.Offer,
        d.Advice,
        d.PolicyVersion,
        d.DecidedBy,
        d.Dscr,
        d.MaxAmountByDscr,
        d.ModelVersion,
        d.Alternatives?.Select(a => new AlternativeDto(a.Title, a.Offer, a.Umbrella, a.Dscr)).ToList(),
        d.NeedsStatement,
        d.MaxAmountByCollateral,
        LimitReason: d.LimitReason,
        OfferDscr: d.OfferDscr,
        Breakdown: d.Breakdown);

    /// <summary>Класс риска простыми словами — то, что клиент видит вместо грейда.</summary>
    private static string ReliabilityOf(RiskClass riskClass) => riskClass switch
    {
        Domain.Scoring.RiskClass.A => "высокая",
        Domain.Scoring.RiskClass.B => "хорошая",
        Domain.Scoring.RiskClass.C => "средняя",
        _ => "низкая",
    };
}

/// <summary>Вариант условий; PD варианта — только бэк-офису.</summary>
public sealed record AlternativeDto(string Title, Offer Offer, bool Umbrella, double Dscr, double? Pd = null);

public sealed record OfferPaymentDto(int Month, decimal Principal, decimal Interest, decimal Fee, decimal Total);

public sealed record OfferScheduleDto(decimal UndrawnFeeRate, decimal Interest, decimal Fee, IReadOnlyList<OfferPaymentDto> Payments)
{
    public static OfferScheduleDto? From(LoanApplication application)
    {
        if (application.Status is not (ApplicationStatus.Approved or ApplicationStatus.CounterOffer or ApplicationStatus.OfferAccepted) ||
            application.Decision?.Offer is not { } offer || ProductCatalog.Get(application.Product).IsRevolving) return null;

        var anchor = BankDay.Of(application.UpdatedAt);
        var split = offer.Tranches is { Count: > 1 };
        var rows = split ? TranchePlan.Schedule(offer.Tranches!, offer.Rate, offer.TermMonths, anchor)
            : AnnuitySchedule.Build(offer.Amount, offer.Rate, offer.TermMonths, anchor);
        return new(split ? LendingPolicy.UndrawnFeeRate : 0, rows.Sum(p => p.Interest), rows.Sum(p => p.Fee),
            rows.Select(p => new OfferPaymentDto(p.No, p.Principal, p.Interest, p.Fee, p.Total)).ToList());
    }
}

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
    CollateralType? CollateralType,
    decimal? CollateralValue,
    ApplicationSource Source,
    ApplicationStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int EnrichmentAttempts,
    PipelineDelayDto? Delay,
    DecisionDto? Decision,
    IReadOnlyList<ApplicationEvent> History,
    IReadOnlyList<DocumentDto> Documents,
    IReadOnlyList<SourceCheckDto> Checks,
    PendingDecisionDto? PendingDecision = null,
    InfoRequest? InfoRequest = null,
    ApplicationChannel Channel = ApplicationChannel.Direct,
    ApplicationAgentDto? Agent = null,
    DateTimeOffset? SubmittedAt = null,
    NextStep? NextStep = null,
    IReadOnlyList<PlannedTranche>? Tranches = null,
    TrancheAdviceRecord? TrancheAdvice = null,
    IReadOnlyList<AvailableApplicationAction>? AvailableActions = null,
    ContactAgreement? ActiveContact = null)
{
    public OfferScheduleDto? OfferSchedule { get; init; }

    /// <summary>Заявка глазами банка.</summary>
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
        a.CollateralType,
        a.CollateralValue,
        a.Source,
        a.Status,
        a.CreatedAt,
        a.UpdatedAt,
        a.EnrichmentAttempts,
        a.IsStalled ? new PipelineDelayDto(a.StalledAt!.Value, a.StallReason!, a.StallMessage!) : null,
        a.Decision is null ? null : DecisionDto.From(a.Decision),
        a.History.OrderBy(h => h.At).ToList(),
        a.Documents.Select(d => new DocumentDto(d.Id, d.FileName, d.Kind, d.SizeBytes, d.UploadedAt, d.Statement, d.BankReceivedAt, d.BankReceivedBy)).ToList(),
        a.Snapshot is null ? [] : SourceCheckDto.From(a.Snapshot, a.ParsedStatement),
        a.PendingDecision is { } p ? new PendingDecisionDto(p.Verdict, p.Terms?.Amount ?? a.Amount, p.Terms?.TermMonths ?? a.TermMonths, p.Terms?.Rate, p.Comment, p.ProposedBy, p.At, p.Terms?.Tranches) : null,
        a.InfoRequest,
        a.Channel,
        ApplicationAgentDto.From(a),
        a.SubmittedAt,
        StepFor(a, ActorRole.Underwriter),
        a.Tranches,
        a.TrancheAdvice,
        ApplicationActionCatalog.For(a, ActorRole.Underwriter, DateTimeOffset.UtcNow))
    {
        CashbackRate = a.CashbackRate,
        CashbackExpected = a.CashbackRate is { } rate ? CashbackPolicy.Calculate(a.Decision?.Offer?.Amount ?? a.Amount, rate) : null,
    };

    /// <summary>Возврат клиенту за подачу через ИИ-ассистента: доля и ожидаемая сумма (по оферте, если она есть). null — не обещан.</summary>
    public decimal? CashbackRate { get; init; }
    public decimal? CashbackExpected { get; init; }

    /// <summary>Просрочка оферты — по текущему времени сервера: шаг показывает то, что доступно сейчас.</summary>
    private static NextStep StepFor(LoanApplication a, ActorRole viewer) => NextSteps.For(a, viewer, DateTimeOffset.UtcNow);

    /// <summary>
    /// Заявка в кабинете клиента: без внутренней оценки банка — в паспорте решения нет балла, PD и грейда,
    /// в журнале вместо них человеческий текст (<see cref="ClientHistory"/>), во второй подписи нет имени сотрудника.
    /// </summary>
    public int DraftRevision { get; init; }
    public Guid? OfferId { get; init; }

    public static ApplicationDto ForClient(LoanApplication a)
    {
        var dto = From(a);
        return dto with
        {
            DraftRevision = a.DraftRevision,
            OfferId = a.BankOfferId,
            Decision = a.Decision is null ? null : DecisionDto.ForClient(a.Decision),
            OfferSchedule = OfferScheduleDto.From(a),
            History = ClientHistory.Of(a),
            PendingDecision = dto.PendingDecision is { } p ? p with { ProposedBy = null, Comment = null } : null,
            NextStep = StepFor(a, ActorRole.Client),
            AvailableActions = ApplicationActionCatalog.For(a, ActorRole.Client, DateTimeOffset.UtcNow),
        };
    }

    /// <summary>
    /// Заявка в кабинете агента: статус, шаг, условия оферты. Без внутренней оценки банка, без причин решения, разбора выписки
    /// и сведений источников — это данные о клиенте. Файлы агент скачать не может, видит только список.
    /// </summary>
    public static ApplicationDto ForAgent(LoanApplication a) => ForAgentAt(a, DateTimeOffset.UtcNow);

    public static ApplicationDto ForAgentAt(LoanApplication a, DateTimeOffset now)
    {
        var dto = ForClient(a);
        return dto with
        {
            Checks = [],
            Decision = dto.Decision is { } d ? d with { Reliability = "", Reasons = [], StopFactors = [], Advice = [], Alternatives = null, Dscr = 0, LimitReason = null, OfferDscr = null, Breakdown = null } : null,
            History = a.History.OrderBy(h => h.At).Select(h => h.Contact is not null || h.ContactClosed == true
                ? h with { ActorId = null } : ClientHistory.ForClient(h)).Select(h => h.To == ApplicationStatus.Rejected ? h with { Note = null } : h).ToList(),
            ActiveContact = a.CurrentContact()?.Contact,
            Documents = dto.Documents.Select(d => d with { Statement = null }).ToList(),
            NextStep = NextSteps.For(a, ActorRole.Agent, now),
            AvailableActions = ApplicationActionCatalog.For(a, ActorRole.Agent, DateTimeOffset.UtcNow),
            // Возврат за ИИ-ассистента — условие банка с клиентом, агенту-посреднику его знать незачем
            CashbackRate = null,
            CashbackExpected = null,
        };
    }
}

/// <summary>
/// Конвейер исчерпал повторы шага: заявка ждёт аналитика. Message — готовый текст для клиента,
/// Reason — коротко для бэк-офиса («БКИ не отвечает»). Пока заявка движется, поле пустое.
/// </summary>
public sealed record PipelineDelayDto(DateTimeOffset Since, string Reason, string Message);

/// <summary>
/// Что конвейер узнал из каждого источника — коротко и по-человечески, для трекера клиента.
/// Это сведения о самой компании клиента, на их получение он дал согласия при подаче.
/// </summary>
public sealed record SourceCheckDto(string Source, string Result, bool Ok)
{
    public static IReadOnlyList<SourceCheckDto> From(EnrichmentSnapshot s, StatementSummary? statement)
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
                  + (b.Loans.Count(l => l.FloatingRate) is var floating and > 0
                      ? $"; с плавающей ставкой: {floating} — в DSCR с ростом ставки на {CreditPolicy.RateShock * 100:0.#} п. п., {CreditPolicy.StressedPayments(b):N0} ₽/мес"
                      : "")
                  + (b.Overdue30Last12m > 0 ? $", просрочек 30+ за год: {b.Overdue30Last12m}" : ", просрочек нет"),
                !b.OverdueNow && b.Overdue30Last12m == 0),
            s.Account.HasStatements
                ? new("Обороты по счёту", $"В среднем {s.Account.AvgDailyIncome * 30 / 1000m:N0} тыс. ₽ поступлений в месяц", true)
                : statement is not null
                    ? new("Выписка другого банка",
                        $"{statement.Operations} операций за {Math.Round(statement.Months)} мес.: поступления {statement.AvgMonthlyInflow / 1000m:N0} тыс. ₽ в месяц, "
                        + $"за год с учётом сезона ≈ {statement.AnnualInflow / 1_000_000m:0.#} млн ₽ (месяцы вне выписки — по худшему месяцу); "
                        + $"остаётся после расходов {statement.AnnualMonthlyCfads / 1000m:N0} тыс. ₽ в месяц в среднем за год"
                        + (statement.NonRevenueInflow > 0 ? $"; не выручка (свои счета, кредиты и займы): {statement.NonRevenueInflow / 1000m:N0} тыс. ₽" : ""),
                        statement.AnnualMonthlyCfads > 0)
                    : new("Обороты по счёту", "Счёт в другом банке — нужна выписка", false),
        ];
    }
}

/// <summary>Для бэк-офиса — плюс снимок данных из источников (на каких данных принято решение).</summary>
/// <summary>Карточка аналитика: заявка целиком, снимок источников и совокупный долг клиента для сводки.</summary>
public sealed record BackofficeApplicationDto(ApplicationDto Application, EnrichmentSnapshot? Snapshot, ClientDebt? Debt = null);

/// <summary>Statement — итоги разобранной выписки: период, обороты, регулярные расходы (у других документов пусто).</summary>
public sealed record DocumentDto(Guid Id, string FileName, DocumentKind Kind, long SizeBytes, DateTimeOffset UploadedAt, StatementSummary? Statement, DateTimeOffset? BankReceivedAt, string? BankReceivedBy);

public sealed record CompanyProfileDto(CompanyRegistration Registration, int BusinessAgeMonths, bool BankSeesTurnover, decimal AverageMonthlyTurnover)
{
    public static CompanyProfileDto From(CompanyProfile p) => new(p.Registration, p.BusinessAgeMonths, p.BankSeesTurnover, p.AverageMonthlyTurnover);
}

public sealed record CashflowPointDto(DateOnly Date, decimal Balance, bool IsForecast, IReadOnlyList<string> Payments);

/// <summary>
/// ActiveOverdraft — уже одобренный или выданный лимит: кабинет показывает, что разрыв закрыт им, и радар второй не предлагает.
/// RadarNotice — почему нет предложения при разрыве (например, кредитное бюро не отвечает); прогноз при этом есть.
/// </summary>
/// <summary>Предложение радара в кабинете клиента — паспорт решения без внутренней оценки банка.</summary>
public sealed record RadarOfferDto(ProductCode Product, decimal Amount, bool CoversGap, DecisionDto Decision);

public sealed record CashflowDto(decimal AverageMonthlyTurnover, CashGap? Gap, RadarOfferDto? RadarOffer, BankExposure? ActiveOverdraft, IReadOnlyList<CashflowPointDto> Points, string? RadarNotice = null, GapCoverage? Coverage = null)
{
    public static CashflowDto From(CashflowInsight insight) => From(insight.Forecast, insight.Offer, insight.ActiveOverdraft) with { RadarNotice = insight.RadarNotice, Coverage = insight.Coverage };

    private static CashflowDto From(CashflowForecast f, RadarOffer? offer, BankExposure? activeOverdraft) => new(
        Math.Round(f.AverageMonthlyTurnover),
        f.Gap,
        offer is null ? null : new RadarOfferDto(offer.Product, offer.Amount, offer.CoversGap, DecisionDto.ForClient(offer.Decision)),
        activeOverdraft,
        f.History.Concat(f.Forecast)
            .Select(p => new CashflowPointDto(p.Date, Math.Round(p.Balance), p.IsForecast, p.Outflows.Select(o => $"{o.Name}: −{o.Amount:N0} ₽").ToList()))
            .ToList());
}

public sealed record AssistantRequest(string Message, IReadOnlyList<AlfaVovremya.Application.Ai.ChatTurn>? History);

public sealed record AiStatusDto(bool LlmAvailable, string? Model, string Mode);

/// <summary>Запись журнала автономии ИИ.</summary>
public sealed record AiActionDto(Guid Id, DateTimeOffset At, string ActorId, string CompanyInn, string Request, string Tool, int Level, string? Model, Domain.Autonomy.AiActionStatus Status, string? DecidedBy, DateTimeOffset? DecidedAt, Guid? ResultId)
{
    public static AiActionDto From(Domain.Autonomy.AiAction a) => new(a.Id, a.At, a.ActorId, a.CompanyInn, a.Request, a.Tool, a.Level, a.Model, a.Status, a.DecidedBy, a.DecidedAt, a.ResultId);
}
