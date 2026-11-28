using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Scoring;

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
/// Параметры продукта и его кредитной политики: MaxPdAuto — до какой PD решение без человека, MaxPdManual — до какой
/// PD заявку вообще рассматриваем. Фронт берёт каталог отсюда же (GET /api/v1/products), копии во фронте нет.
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
    string DecisionTime,
    IReadOnlyList<string> Purposes,
    decimal CostOfRisk,
    decimal LimitFeeRate = 0)
{
    // LimitFeeRate — комиссия за лимит, доля от лимита в год (овердрафт: 1%, как в business/model.py).
    // CostOfRisk — стоимость риска через цикл, доля от суммы под риском в год (у овердрафта — от лимита: к дефолту
    // лимит выбран полностью). Та же цифра в NPV business/model.py: цена и бизнес-модель считают один риск.

    /// <summary>Сколько аналитик смотрит заявку, если её не решило правило: одна правда для советов движка, трекера и ленты.</summary>
    public const string AnalystTime = "до 1 рабочего дня";

    /// <summary>
    /// Срок решения у аналитика. Продукт без авторешения (залоговый: проверка залога и оценки) — срок из каталога,
    /// остальные — <see cref="AnalystTime"/>. Срок в каталоге (DecisionTime) — обещание клиенту на витрине.
    /// </summary>
    public string ReviewTime => AutoDecisionLimit == 0 ? DecisionTime : AnalystTime;

    /// <summary>Возобновляемый лимит: гасится с поступлений, а не аннуитетом.</summary>
    public bool IsRevolving => Code == ProductCode.Overdraft;

    /// <summary>Залог для продукта без залога — ошибка; залог (заявленный или обязательный) — с видом и оценкой: без неё лимит по LTV не посчитать.</summary>
    public void EnsureCollateralAllowed(bool collateral, Pledge? pledge)
    {
        if (Collateral == CollateralPolicy.None && collateral)
            throw new DomainException($"Продукт «{Name}» выдаётся без залога");
        // Банк даёт под залог только долю его стоимости
        if ((collateral || Collateral == CollateralPolicy.Required) && pledge is null)
            throw new DomainException($"Укажите вид и оценочную стоимость залога: под недвижимость банк даёт до {Pledge.MaxLtvRealEstate:P0} стоимости, под оборудование — до {Pledge.MaxLtvEquipment:P0}");
    }

    public void EnsureTermsAllowed(decimal amount, int termMonths)
    {
        if (decimal.Round(amount, 2) != amount) throw new DomainException("Сумма — с точностью до копейки");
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
            100_000m, 20_000_000m, 12, 12, 0.24m, CollateralPolicy.None, 6, 5_000_000m, 0.3m, 0.06, 0.12, "за 2 минуты",
            ["Кассовый разрыв", "Зарплата и налоги", "Оплата поставщику"], CostOfRisk: 0.028m, LimitFeeRate: 0.01m),
        new(ProductCode.Express, "Экспресс-кредит",
            "На любые цели бизнеса без залога и визита в офис",
            300_000m, 5_000_000m, 6, 36, 0.225m, CollateralPolicy.None, 9, 5_000_000m, 1.5m, 0.05, 0.10, "за 5 минут",
            ["Оборудование", "Закупка товара", "Ремонт", "Маркетинг"], CostOfRisk: 0.035m),
        new(ProductCode.Growth, "Кредит на развитие",
            "Крупная сумма на рост: новая точка, транспорт, расширение",
            1_000_000m, 30_000_000m, 12, 60, 0.21m, CollateralPolicy.Optional, 12, 10_000_000m, 3m, 0.04, 0.10, CreditProduct.AnalystTime,
            ["Открытие новой точки", "Покупка транспорта", "Расширение производства"], CostOfRisk: 0.025m),
        new(ProductCode.Secured, "Инвестиционный под залог",
            "До 150 млн под залог недвижимости или оборудования",
            5_000_000m, 150_000_000m, 24, 120, 0.20m, CollateralPolicy.Required, 24, 0m, 8m, 0.04, 0.12, "3–5 рабочих дней",
            ["Покупка недвижимости", "Модернизация производства", "Крупный проект"], CostOfRisk: 0.015m),
    ];

    public static CreditProduct Get(ProductCode code) =>
        All.FirstOrDefault(p => p.Code == code) ?? throw new DomainException($"Неизвестный продукт {code}");
}
