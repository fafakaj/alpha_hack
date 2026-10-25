using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Domain.Products;

public enum ProductCode
{
    Overdraft,
    Express,
    Growth,
    Secured,
}

public enum CollateralPolicy
{
    None,
    Optional,
    Required,
}

/// <summary>
/// Параметры продукта и его кредитной политики (credit-policy.json). MaxPdAuto и MaxPdManual — пороги PD при
/// эталонной потере ReferenceLgd: политика сравнивает с ними ожидаемые потери EL = PD × LGD, поэтому обеспечение
/// (залог, поручительство) снижает LGD, а не «ослабляет» оценку риска. Фронт получает продукты из API.
/// </summary>
public sealed record CreditProduct(
    ProductCode Code,
    string Name,
    string Tagline,
    decimal MinAmount,
    decimal MaxAmount,
    int MinTerm,
    int MaxTerm,
    decimal BaseRate,
    CollateralPolicy Collateral,
    int MinBusinessAgeMonths,
    decimal AutoDecisionLimit,
    decimal TurnoverMultiplier,
    double MaxPdAuto,
    double MaxPdManual,
    double ReferenceLgd,
    string DecisionTime,
    IReadOnlyList<string> Purposes)
{
    /// <summary>Возобновляемый лимит: гасится с поступлений, проценты — только за дни в минусе.</summary>
    public bool IsRevolving => Code == ProductCode.Overdraft;

    public void EnsureTermsAllowed(decimal amount, int termMonths)
    {
        if (amount < MinAmount || amount > MaxAmount)
            throw new DomainException($"Сумма для продукта «{Name}» — от {MinAmount:N0} до {MaxAmount:N0} ₽");
        if (termMonths < MinTerm || termMonths > MaxTerm)
            throw new DomainException($"Срок для продукта «{Name}» — от {MinTerm} до {MaxTerm} мес.");
    }
}

public static class ProductCatalog
{
    public static IReadOnlyList<CreditProduct> All => Scoring.CreditPolicy.Config.Products;

    public static CreditProduct Get(ProductCode code) =>
        All.FirstOrDefault(p => p.Code == code) ?? throw new DomainException($"Неизвестный продукт {code}");
}
