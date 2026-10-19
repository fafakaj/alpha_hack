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

/// <summary>Параметры продукта и его кредитной политики. Значения синхронизированы с frontend/src/domain/products.ts.</summary>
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
    int MinScoreAuto,
    int MinScoreManual,
    string DecisionTime,
    IReadOnlyList<string> Purposes)
{
    /// <summary>Возобновляемый лимит: гасится с поступлений, а не аннуитетом.</summary>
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
    public static IReadOnlyList<CreditProduct> All { get; } =
    [
        new(ProductCode.Overdraft, "Овердрафт",
            "Закрыть кассовый разрыв: деньги списываются, когда на счёте ноль, и гасятся с поступлений",
            100_000m, 20_000_000m, 12, 12, 0.19m, CollateralPolicy.None, 6, 5_000_000m, 0.3m, 600, 540, "за 2 минуты",
            ["Кассовый разрыв", "Зарплата и налоги", "Оплата поставщику"]),
        new(ProductCode.Express, "Экспресс-кредит",
            "На любые цели бизнеса без залога и визита в офис",
            300_000m, 5_000_000m, 6, 36, 0.21m, CollateralPolicy.None, 9, 5_000_000m, 1.5m, 620, 560, "за 5 минут",
            ["Оборудование", "Закупка товара", "Ремонт", "Маркетинг"]),
        new(ProductCode.Growth, "Кредит на развитие",
            "Крупная сумма на рост: новая точка, транспорт, расширение",
            1_000_000m, 30_000_000m, 12, 60, 0.18m, CollateralPolicy.Optional, 12, 10_000_000m, 3m, 640, 570, "до 1 дня",
            ["Открытие новой точки", "Покупка транспорта", "Расширение производства"]),
        new(ProductCode.Secured, "Инвестиционный под залог",
            "До 150 млн под залог недвижимости или оборудования",
            5_000_000m, 150_000_000m, 24, 120, 0.165m, CollateralPolicy.Required, 24, 0m, 8m, 999, 560, "3–5 дней",
            ["Покупка недвижимости", "Модернизация производства", "Крупный проект"]),
    ];

    public static CreditProduct Get(ProductCode code) =>
        All.FirstOrDefault(p => p.Code == code) ?? throw new DomainException($"Неизвестный продукт {code}");
}
