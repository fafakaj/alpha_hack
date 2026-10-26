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
    DateTimeOffset? ValidUntil = null);

/// <summary>Pledge — вид и оценочная стоимость залога; без неё залог не оценён и лимит по LTV не считается (расчёт предварительный).</summary>
public sealed record LoanRequest(ProductCode Product, decimal Amount, int TermMonths, bool Collateral, bool Umbrella, Pledge? Pledge = null);

/// <summary>Вариант контрпредложения из перебора сетки «сумма × срок × обеспечение».</summary>
public sealed record Alternative(string Title, Offer Offer, bool Umbrella, double Pd, double Dscr);

/// <summary>
/// Паспорт решения: исход, балл и PD скоркарты, причины, стоп-факторы, DSCR и лимит, оферта и варианты,
/// советы, версии модели и политики (по ним решение можно воспроизвести).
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
    bool UmbrellaHelps = false);

/// <summary>Продукт нашего банка, уже одобренный или выданный клиенту: в бюро его ещё нет, но платить по нему придётся.</summary>
/// <summary>Обязательство клиента в нашем банке. InProgress — заявка ещё в работе: учтена консервативно, по запросу или оферте.</summary>
public sealed record BankExposure(ProductCode Product, decimal Amount, decimal MonthlyPayment, string Number, bool InProgress = false);
