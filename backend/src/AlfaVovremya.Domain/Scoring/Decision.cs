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

/// <summary>
/// Условия оферты. Кредит: MonthlyPayment — аннуитет, Overpayment — проценты за весь срок.
/// Овердрафт (Revolving): платежа по графику нет, долг гасится с поступлений; MonthlyPayment — проценты за месяц,
/// если весь лимит занят все 30 дней (максимум), DailyInterest — проценты за один день на весь лимит, Overpayment — 0.
/// </summary>
public sealed record Offer(decimal Amount, int TermMonths, decimal Rate, decimal MonthlyPayment, decimal Overpayment, bool Revolving = false, decimal DailyInterest = 0);

/// <summary>CollateralValue — оценочная стоимость залога (для LTV и LGD), если залог есть.</summary>
public sealed record LoanRequest(ProductCode Product, decimal Amount, int TermMonths, bool Collateral, bool Umbrella, decimal? CollateralValue = null);

/// <summary>Оценка запрошенных условий, когда банк предлагает другие: чтобы объяснить, почему запрос не прошёл.</summary>
public sealed record RequestedAssessment(decimal Amount, int TermMonths, int Score, RiskClass RiskClass, double Pd, double Dscr);

/// <summary>Вариант контрпредложения из перебора сетки «сумма × срок × обеспечение».</summary>
public sealed record Alternative(string Title, Offer Offer, bool Umbrella, double Pd, double Dscr);

/// <summary>
/// Паспорт решения: исход, балл и PD скоркарты (при контрпредложении — для предложенных условий, запрошенные — в Requested), причины, стоп-факторы, DSCR и лимит, оферта и варианты,
/// советы, версии модели и политики (по ним решение можно воспроизвести).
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
    double Lgd = 0,
    double ExpectedLoss = 0,
    RequestedAssessment? Requested = null,
    IReadOnlyList<string>? Conditions = null);

/// <summary>
/// Продукт нашего банка, уже одобренный или выданный клиенту: в бюро его ещё нет, но платить по нему придётся.
/// MonthlyPayment — нагрузка для DSCR (у овердрафта — проценты и погашение лимита, а не «платёж по графику»).
/// </summary>
public sealed record BankExposure(ProductCode Product, decimal Amount, decimal MonthlyPayment, string Number);
