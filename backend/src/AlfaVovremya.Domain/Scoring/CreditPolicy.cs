using System.Text.Json;
using System.Text.Json.Serialization;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;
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
    public static decimal MonthlyCfadsByAccount(AccountProfile account, decimal bureauPayments)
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

/// <summary>Параметры политики из credit-policy.json (вшит в сборку, версия — в каждом решении).</summary>
public sealed record PolicyConfig(
    string Version,
    decimal MinDscr,
    decimal StressBuffer,
    decimal ExistingDebtStress,
    double PdCeiling,
    LgdSettings Lgd,
    CollateralSettings Collateral,
    UmbrellaSettings Umbrella,
    RevolvingSettings Overdraft,
    IReadOnlyList<CreditProduct> Products);

/// <summary>Потери при дефолте без обеспечения и минимальная потеря при любом обеспечении.</summary>
public sealed record LgdSettings(double Unsecured, double Floor);

/// <summary>MaxLtv — сумма кредита не больше этой доли оценки залога; Haircut — дисконт при реализации залога.</summary>
public sealed record CollateralSettings(decimal MaxLtv, decimal Haircut);

/// <summary>Зонтичное поручительство Корпорации МСП: покрытие потерь, комиссия за поручительство, исключённые ОКВЭД.</summary>
public sealed record UmbrellaSettings(double Coverage, decimal FeeRate, IReadOnlyList<string> ExcludedOkvedPrefixes);

/// <summary>Овердрафт: для DSCR считаем, что лимит гасится за RepaymentMonths; раз в ZeroBalanceDays задолженность обнуляется.</summary>
public sealed record RevolvingSettings(int RepaymentMonths, int ZeroBalanceDays);

/// <summary>Почему поручительство Корпорации МСП недоступно (null — доступно).</summary>
public sealed record UmbrellaCheck(bool Available, string? Reason);

/// <summary>
/// Кредитная политика — отдельно от модели риска (research/02 §A.0): модель даёт PD, решение принимает политика.
/// Ёмкость (DSCR ≥ 1,25) одинакова для всех: обеспечение не увеличивает поток бизнеса. Обеспечение снижает потери
/// при дефолте (LGD), поэтому влияет на ожидаемые потери EL = PD × LGD, пороги одобрения и ставку.
/// </summary>
public static class CreditPolicy
{
    private static readonly Lazy<PolicyConfig> Embedded = new(Load);

    public static PolicyConfig Config => Embedded.Value;

    public static string Version => Config.Version;

    public static decimal MinDscr => Config.MinDscr;

    // ---------- Ожидаемые потери ----------

    /// <summary>
    /// LGD заявки: без обеспечения — 60%; залог снижает потерю на реализуемую часть (оценка × (1 − дисконт));
    /// поручительство Корпорации МСП покрывает половину оставшейся потери. Не ниже 10%.
    /// </summary>
    public static double Lgd(LoanRequest request)
    {
        var c = Config;
        var lgd = c.Lgd.Unsecured;
        if (request.Collateral && request.CollateralValue is > 0 && request.Amount > 0)
        {
            var recovery = request.CollateralValue.Value * (1 - c.Collateral.Haircut);
            lgd *= Math.Max(0, 1 - (double)(recovery / request.Amount));
        }
        if (request.Umbrella) lgd *= 1 - c.Umbrella.Coverage;
        return Math.Max(c.Lgd.Floor, lgd);
    }

    /// <summary>Автоматическое одобрение: EL не выше порога продукта и PD не выше потолка политики.</summary>
    public static bool WithinAuto(CreditProduct product, double pd, double lgd) =>
        pd <= Config.PdCeiling && pd * lgd <= product.MaxPdAuto * product.ReferenceLgd + 1e-12;

    /// <summary>Рассматриваем вообще (вручную): EL не выше ручного порога и PD не выше потолка.</summary>
    public static bool WithinManual(CreditProduct product, double pd, double lgd) =>
        pd <= Config.PdCeiling && pd * lgd <= product.MaxPdManual * product.ReferenceLgd + 1e-12;

    // ---------- Ставка ----------

    /// <summary>Верхняя граница PD грейда: A/B/C — из шкалы модели, D — потолок политики.</summary>
    public static double GradePdCap(RiskClass grade) => grade == RiskClass.D
        ? Config.PdCeiling
        : ScorecardModel.Embedded.Grades.First(g => g.Grade == grade).MaxPd;

    /// <summary>
    /// Ставка по риску: базовая ставка продукта (фондирование, расходы, капитал, маржа и потери грейда A при эталонной LGD)
    /// + доплата за ожидаемые потери своего грейда с учётом обеспечения + комиссия Корпорации МСП за поручительство.
    /// Так надбавка любого грейда покрывает его EL, а обеспечение снижает ставку через LGD.
    /// </summary>
    public static decimal RateFor(CreditProduct product, RiskClass grade, LoanRequest request)
    {
        var el = GradePdCap(grade) * Lgd(request);
        var baseEl = GradePdCap(RiskClass.A) * product.ReferenceLgd;
        var fee = request.Umbrella ? Config.Umbrella.FeeRate * (decimal)Config.Umbrella.Coverage : 0m;
        return Math.Round(product.BaseRate + (decimal)(el - baseEl) + fee, 3);
    }

    /// <summary>Риск-надбавка грейда без обеспечения — для подсказок и проверки коридора андеррайтера.</summary>
    public static decimal RiskPremium(CreditProduct product, RiskClass grade) =>
        Math.Round((decimal)((GradePdCap(grade) - GradePdCap(RiskClass.A)) * product.ReferenceLgd), 3);

    /// <summary>
    /// DSCR и лимит считаем по стрессовой ставке: ставка своего грейда с учётом обеспечения плюс запас на рост ставок.
    /// Ни один грейд не оценивается по ставке ниже той, по которой он будет платить (движок уточняет грейд итерациями).
    /// </summary>
    public static decimal StressRate(CreditProduct product, RiskClass grade, LoanRequest request) => RateFor(product, grade, request) + Config.StressBuffer;

    // ---------- Обслуживание долга ----------

    /// <summary>
    /// Платёж для DSCR. Кредит — аннуитет по стрессовой ставке. Овердрафт — проценты по стрессовой ставке на весь
    /// лимит плюс погашение лимита за 12 месяцев: консервативно, как будто лимит выбран полностью.
    /// </summary>
    public static decimal DebtService(CreditProduct product, decimal amount, int termMonths, decimal stressRate) =>
        product.IsRevolving
            ? RevolvingService(amount, stressRate)
            : Finance.AnnuityPayment(amount, stressRate, termMonths);

    /// <summary>Нагрузка уже выданного продукта нашего банка — по его фактической ставке.</summary>
    public static decimal DebtService(CreditProduct product, Offer offer) =>
        product.IsRevolving ? RevolvingService(offer.Amount, offer.Rate) : offer.MonthlyPayment;

    private static decimal RevolvingService(decimal limit, decimal rate) =>
        Math.Round(limit * rate / 12 + limit / Config.Overdraft.RepaymentMonths, 2);

    /// <summary>Сколько можно взять, если обслуживание долга не больше <paramref name="payment"/> в месяц.</summary>
    public static decimal PrincipalFor(CreditProduct product, decimal payment, int termMonths, decimal stressRate) =>
        product.IsRevolving
            ? Math.Round(payment / (stressRate / 12 + 1m / Config.Overdraft.RepaymentMonths), 2)
            : Finance.PrincipalForPayment(payment, stressRate, termMonths);

    /// <summary>Платежи по кредитам из бюро — со стрессом: у части кредитов плавающая ставка.</summary>
    public static decimal StressedBureauPayments(BureauReport bureau) => Math.Round(bureau.MonthlyPayments * Config.ExistingDebtStress, 2);

    // ---------- Лимиты ----------

    /// <summary>Лимит по обороту: овердрафт — до 30% месячного оборота, кредиты — кратно обороту.</summary>
    public static decimal TurnoverCap(CreditProduct product, decimal monthlyTurnover) => monthlyTurnover * product.TurnoverMultiplier;

    /// <summary>Лимит по залогу (LTV): для продукта с обязательным залогом сумма не больше 70% оценки залога.</summary>
    public static decimal? CollateralCap(CreditProduct product, LoanRequest request) =>
        product.Collateral == CollateralPolicy.Required ? (request.CollateralValue ?? 0) * Config.Collateral.MaxLtv : null;

    /// <summary>
    /// «Зонтичное» поручительство Корпорации МСП: компания должна быть в Едином реестре субъектов МСП
    /// (проверяется на обогащении), основной ОКВЭД не 47 (розничная торговля) — corpmsp.ru, research/01 §D.4.
    /// </summary>
    public static UmbrellaCheck Umbrella(CompanyRegistration registration, SmeRegistryEntry? sme, CreditProduct product)
    {
        if (product.Collateral == CollateralPolicy.Required) return new(false, "для кредита под залог поручительство не нужно");
        if (Config.Umbrella.ExcludedOkvedPrefixes.Any(p => registration.Okved.TrimStart().StartsWith(p, StringComparison.Ordinal)))
            return new(false, "при основном ОКВЭД 47 (розничная торговля) Корпорация МСП не поручается");
        if (sme is null) return new(false, "реестр МСП не проверен");
        if (!sme.Included) return new(false, "компании нет в Едином реестре субъектов МСП");
        return new(true, null);
    }

    /// <summary>Сумма вниз до шага 100 тыс. ₽ — так лимиты выглядят в оферте.</summary>
    public static decimal RoundDown(decimal amount) => Math.Max(0, Math.Floor(amount / 100_000m) * 100_000m);

    /// <summary>Сроки, которые пробуем при подборе контрпредложения: запрошенный и до двух более длинных.</summary>
    public static IReadOnlyList<int> LongerTerms(CreditProduct product, int requested) =>
        new[] { 12, 24, 36, 48, 60, 84, 120 }
            .Where(t => t > requested && t >= product.MinTerm && t <= product.MaxTerm)
            .Take(2)
            .ToList();

    public static PolicyConfig Parse(Stream json) =>
        JsonSerializer.Deserialize<PolicyConfig>(json, Options) ?? throw new DomainException("Пустой файл политики");

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static PolicyConfig Load()
    {
        using var stream = typeof(CreditPolicy).Assembly.GetManifestResourceStream("credit-policy.json")
            ?? throw new DomainException("credit-policy.json не вшит в сборку");
        var config = Parse(stream);
        if (config.MinDscr <= 1 || config.PdCeiling is <= 0 or >= 1 || config.Products.Count == 0)
            throw new DomainException("Политика: некорректные пороги в credit-policy.json");
        return config;
    }
}
