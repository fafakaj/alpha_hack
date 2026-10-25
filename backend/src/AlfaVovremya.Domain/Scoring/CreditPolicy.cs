using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Domain.Scoring;

/// <summary>Финансовая ёмкость: сколько долга бизнес может обслуживать из своего потока.</summary>
public static class DebtCapacity
{
    /// <summary>Поток на обслуживание долга в месяц (CFADS) по отрасли = оборот × рентабельность отрасли ФНС.</summary>
    public static decimal MonthlyCfads(decimal monthlyTurnover, decimal margin) => Math.Round(monthlyTurnover * margin, 2);

    /// <summary>
    /// CFADS по счёту: средние поступления минус все регулярные расходы, кроме платежей по кредитам из бюро
    /// (их учитывает знаменатель DSCR). Вывод собственнику у ИП — тоже расход.
    /// </summary>
    public static decimal MonthlyCfadsByAccount(Borrowers.AccountProfile account, decimal bureauPayments)
    {
        var income = account.AvgDailyIncome * 30.4m * account.Seasonality.Average();
        var outflows = account.Recurring.Sum(p => p.Amount * (p.Months?.Count ?? 12) / 12m);
        return Math.Round(income - outflows + bureauPayments, 2);
    }

    /// <summary>Консервативно: берём меньшую из оценок — по отрасли и по фактическому потоку счёта.</summary>
    public static decimal ConservativeCfads(decimal byIndustry, decimal byAccount) => Math.Max(0, Math.Min(byIndustry, byAccount));

    public static double Dscr(decimal cfads, decimal debtService) =>
        debtService <= 0 ? ScoringContext.MaxDscr : Math.Min(ScoringContext.MaxDscr, (double)(cfads / debtService));

    /// <summary>Максимальный новый платёж, при котором DSCR не опускается ниже порога.</summary>
    public static decimal MaxNewPayment(decimal cfads, decimal existingPayments, decimal minDscr) =>
        Math.Max(0, cfads / minDscr - existingPayments);
}

/// <summary>
/// Кредитная политика — отдельно от модели риска (research/02 §A.0): модель даёт PD, решение принимает политика.
/// Пороги PD задаются на продукте, пороги DSCR и надбавки — здесь. Версия политики попадает в паспорт решения.
/// </summary>
public static class CreditPolicy
{
    public const string Version = "policy-2026.10.2";

    /// <summary>Минимальный DSCR: без обеспечения 1,25; с залогом 1,15; с поручительством Корпорации МСП 1,1.</summary>
    public const decimal MinDscr = 1.25m;
    public const decimal MinDscrCollateral = 1.15m;
    public const decimal MinDscrUmbrella = 1.10m;

    /// <summary>Поручительство покрывает 50% потерь, поэтому автоматически одобряем при PD на 2 п. п. выше.</summary>
    public const double UmbrellaPdRelief = 0.02;

    public static decimal MinDscrFor(LoanRequest request) =>
        request.Umbrella ? MinDscrUmbrella : request.Collateral ? MinDscrCollateral : MinDscr;

    public static double MaxPdAuto(CreditProduct product, LoanRequest request) =>
        product.MaxPdAuto + (request.Umbrella ? UmbrellaPdRelief : 0);

    public static double MaxPdManual(CreditProduct product, LoanRequest request) =>
        product.MaxPdManual + (request.Umbrella ? UmbrellaPdRelief : 0);

    /// <summary>DSCR и лимит считаем по стрессовой ставке (база + надбавка грейда C): запас на случай роста ставки и надбавки за риск.</summary>
    public static decimal StressRate(CreditProduct product) => product.BaseRate + 0.035m;

    /// <summary>Ставка = базовая ставка продукта + надбавка за грейд − скидка за обеспечение.</summary>
    public static decimal RateFor(CreditProduct product, RiskClass grade, LoanRequest request)
    {
        var premium = grade switch
        {
            RiskClass.A => 0m,
            RiskClass.B => 0.015m,
            RiskClass.C => 0.035m,
            _ => 0.06m,
        };
        var support = request.Umbrella ? -0.02m
            : request.Collateral && product.Collateral != CollateralPolicy.Required ? -0.01m
            : 0m;
        return product.BaseRate + premium + support;
    }

    /// <summary>Лимит по обороту: овердрафт — до 30% месячного оборота, кредиты — кратно обороту.</summary>
    public static decimal TurnoverCap(CreditProduct product, decimal monthlyTurnover, bool umbrella) =>
        monthlyTurnover * product.TurnoverMultiplier * (umbrella ? 1.3m : 1m);

    /// <summary>
    /// «Зонтичное» поручительство Корпорации МСП не выдаётся при основном ОКВЭД 47 (розничная торговля)
    /// — corpmsp.ru, research/01 §D.4.
    /// </summary>
    public static bool UmbrellaAvailable(CompanyRegistration registration, CreditProduct product) =>
        product.Collateral != CollateralPolicy.Required && !registration.Okved.TrimStart().StartsWith("47", StringComparison.Ordinal);

    /// <summary>Сумма вниз до шага 100 тыс. ₽ — так лимиты выглядят в оферте.</summary>
    public static decimal RoundDown(decimal amount) => Math.Max(0, Math.Floor(amount / 100_000m) * 100_000m);

    /// <summary>Сроки, которые пробуем при подборе контрпредложения: запрошенный и до двух более длинных.</summary>
    public static IReadOnlyList<int> LongerTerms(CreditProduct product, int requested) =>
        new[] { 12, 24, 36, 48, 60, 84, 120 }
            .Where(t => t > requested && t >= product.MinTerm && t <= product.MaxTerm)
            .Take(2)
            .ToList();
}
