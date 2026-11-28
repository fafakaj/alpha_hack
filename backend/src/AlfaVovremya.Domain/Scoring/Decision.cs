using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Domain.Scoring;

public enum Outcome
{
    Approved,
    CounterOffer,
    ManualReview,
    Rejected,
}

public enum RiskClass
{
    A,
    B,
    C,
    D,
}

public enum ReasonImpact
{
    Positive,
    Negative,
    Neutral,
}

public enum DecisionMaker
{
    Auto,
    Underwriter,
}

/// <summary>Причина (reason code) с вкладом в балл. Текст — для клиента, код — для аналитики и LLM-объяснений.</summary>
public sealed record Reason(string Code, string Text, int Points)
{
    public ReasonImpact Impact => Points switch
    {
        > 0 => ReasonImpact.Positive,
        < 0 => ReasonImpact.Negative,
        _ => ReasonImpact.Neutral,
    };
}

/// <summary>Оферта. LimitFeePerYear / LimitFeePerMonth — комиссия за лимит (у овердрафта), она входит в платёж и переплату.</summary>
/// <param name="ValidUntil">До какого момента клиент может принять оферту; у расчёта калькулятора — нет срока.</param>
public sealed record Offer(decimal Amount, int TermMonths, decimal Rate, decimal MonthlyPayment, decimal Overpayment, decimal LimitFeePerYear = 0, decimal LimitFeePerMonth = 0,
    DateTimeOffset? ValidUntil = null, IReadOnlyList<Lending.PlannedTranche>? Tranches = null)
{
    /// <summary>
    /// Овердрафт: сколько стоит лимит. Считает только сервер, поэтому калькулятор, заявка, оферта, варианты и экран
    /// аналитика показывают одни и те же числа (J16, баг 5). У кредита — пусто.
    /// </summary>
    public RevolvingCost? Revolving => LimitFeePerYear <= 0
        ? null
        : new RevolvingCost(
            Math.Round(Amount * Rate / 365, 2),
            Math.Round(Amount * Rate * 10 / 365, 2),
            MonthlyPayment - LimitFeePerMonth,
            LimitFeePerMonth,
            MonthlyPayment);
}

/// <summary>Проценты при полностью занятом лимите за день, 10 дней и месяц; плата за лимит — отдельно; TotalPerMonth — проценты и плата.</summary>
public sealed record RevolvingCost(decimal InterestPerDay, decimal InterestPer10Days, decimal InterestPerMonth, decimal LimitFeePerMonth, decimal TotalPerMonth);

/// <summary>Что ограничило сумму контрпредложения.</summary>
public enum LimitedBy
{
    Cashflow,
    Turnover,
    Collateral,
    ClientLimit,
    ProductMax,
    Risk,
}

/// <summary>Фактическое ограничение суммы: код и текст для клиента («30% месячного оборота»).</summary>
public sealed record LimitReason(LimitedBy Code, string Text);

/// <summary>Pledge — вид и оценочная стоимость залога; без неё залог не оценён и лимит по LTV не считается (расчёт предварительный).</summary>
public sealed record LoanRequest(ProductCode Product, decimal Amount, int TermMonths, bool Collateral, bool Umbrella, Pledge? Pledge = null);

/// <summary>Вариант контрпредложения из перебора сетки «сумма × срок × обеспечение».</summary>
public sealed record Alternative(string Title, Offer Offer, bool Umbrella, double Pd, double Dscr);

/// <summary>
/// Паспорт решения: исход, балл и PD скоркарты, причины, стоп-факторы, DSCR и лимит, оферта и варианты,
/// советы, версии модели и политики (по ним решение можно воспроизвести).
/// LimitReason — почему сумма меньше запрошенной; OfferPd и OfferDscr — оценка предложенных условий (Pd и Dscr — запрошенных).
/// NeedsStatement — расчёт предварительный: банк не видит счёт клиента, заявка попросит выписку (как в конвейере).
/// </summary>
public sealed record Decision(
    Outcome Outcome,
    int Score,
    RiskClass RiskClass,
    IReadOnlyList<Reason> Reasons,
    IReadOnlyList<string> StopFactors,
    decimal Limit,
    Offer? Offer,
    IReadOnlyList<string> Advice,
    string PolicyVersion,
    DecisionMaker DecidedBy,
    double Pd = 0,
    double Dscr = 0,
    decimal MaxAmountByDscr = 0,
    string ModelVersion = "",
    IReadOnlyList<Alternative>? Alternatives = null,
    bool NeedsStatement = false,
    decimal? MaxAmountByCollateral = null,
    bool UmbrellaHelps = false,
    LimitReason? LimitReason = null,
    double? OfferPd = null,
    double? OfferDscr = null,
    LimitBreakdown? Breakdown = null);

/// <summary>Один потолок суммы и из чего он получился — словами и числами клиента.</summary>
public sealed record LimitCeiling(LimitedBy Code, decimal Amount, string Basis);

/// <summary>Потолок суммы на другом сроке: у кредита от срока зависит платёж, а значит и сколько выдержит поток.</summary>
public sealed record TermLimit(int TermMonths, decimal Amount);

/// <summary>
/// Почему лимит именно такой: все потолки суммы на запрошенных сроке и обеспечении (лимит — наименьший из них),
/// потолок на других сроках и до какой суммы решение принимает движок, а с какой — аналитик (и два аналитика).
/// AutoLimit — сколько ещё клиент может получить без человека: лимит авторешения продукта минус обязательства
/// клиента в банке, не выше потолка; 0 — по продукту каждую сделку смотрит аналитик.
/// </summary>
public sealed record LimitBreakdown(
    IReadOnlyList<LimitCeiling> Ceilings,
    LimitedBy Binding,
    decimal Cap,
    IReadOnlyList<TermLimit> ByTerm,
    decimal ProductAutoLimit,
    decimal OwnExposure,
    decimal AutoLimit,
    decimal TwoSignaturesFrom,
    decimal MonthlyCfads,
    decimal ExistingPayments,
    decimal MaxNewPayment,
    decimal StressRate,
    decimal MinDscr);

/// <summary>Обязательство клиента в нашем банке. InProgress — заявка ещё в работе: учтена консервативно, по запросу или оферте. DaysPastDue — просрочка по выданному.</summary>
public sealed record BankExposure(ProductCode Product, decimal Amount, decimal MonthlyPayment, string Number, bool InProgress = false, int DaysPastDue = 0);
