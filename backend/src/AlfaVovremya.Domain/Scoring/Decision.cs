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

public sealed record Offer(decimal Amount, int TermMonths, decimal Rate, decimal MonthlyPayment, decimal Overpayment);

public sealed record LoanRequest(ProductCode Product, decimal Amount, int TermMonths, bool Collateral, bool Umbrella);

/// <summary>Паспорт решения: исход, балл, причины, стоп-факторы, лимит, оферта, советы и версия политики.</summary>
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
    DecisionMaker DecidedBy);
