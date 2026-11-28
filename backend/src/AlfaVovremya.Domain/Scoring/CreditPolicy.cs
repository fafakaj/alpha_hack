using AlfaVovremya.Domain.Common;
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
    /// По выписке другого банка — поток самой выписки: в ней свои платежи по кредитам, и они уже вычтены обратно.
    /// </summary>
    public static decimal MonthlyCfadsByAccount(Borrowers.AccountProfile account, decimal bureauPayments)
    {
        if (account.MonthlyCfads is { } byStatement) return byStatement;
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
/// Аппетит к риску — по ожидаемым потерям EL = PD × LGD: обеспечение и поручительство уменьшают потери (LGD),
/// но не вероятность дефолта и не поток бизнеса, поэтому порог PD и порог DSCR 1,25 от них не зависят.
/// Платёж в DSCR они всё же меняют: стрессовая ставка — цена риска, а она зависит от LGD. С залогом или
/// поручительством ставка ниже, платёж меньше и потолок по DSCR немного выше — клиент и правда платит меньше.
/// Залог ограничивает сумму: не больше LTV × оценочная стоимость (2026.10.4).
/// Текущие кредиты с плавающей ставкой проверяются на тот же рост ставки, что и новый (2026.10.5).
/// Ставки не ниже безубыточной по бизнес-модели, комиссия за лимит овердрафта; контрпредложение без человека —
/// только в пределах лимита авторешения и аппетита по EL, иначе его проверяет аналитик (2026.10.6).
/// Выписка другого банка: месяцы вне выписки — по худшему месяцу, поток — из выписки за год; поступления выше
/// выручки по отчётности в 1,3 раза — к аналитику (2026.10.7).
/// Залог и поручительство — со слов клиента: решение, которое с ними и без них разное, проверяет аналитик (2026.10.8).
/// Лимит авторешения и порог «четырёх глаз» — на клиента: обязательства в банке плюс новая сделка (2026.10.9).
/// Выписка: лизинг остаётся расходом (его может не быть в БКИ), сверка с отчётностью — поступления без НДС у плательщика НДС,
/// выписка без ГИР БО и декларации — к аналитику (2026.10.10).
/// Версия политики попадает в паспорт решения.
/// </summary>
public static class CreditPolicy
{
    public const string Version = "policy-2026.11.25";

    /// <summary>
    /// Минимальный DSCR одинаков для всех: залог и поручительство не добавляют бизнесу денег на платежи.
    /// Платёж в DSCR считается по <see cref="StressRate"/>, а она от обеспечения зависит (через LGD).
    /// </summary>
    public const decimal MinDscr = 1.25m;

    /// <summary>LGD без обеспечения — 45%, под залог недвижимости или оборудования — 35% (базовый IRB-подход, Basel II).</summary>
    public const double LgdUnsecured = 0.45;
    public const double LgdSecured = 0.35;

    /// <summary>Зонтичное поручительство Корпорации МСП покрывает до 50% суммы кредита.</summary>
    public const double UmbrellaCoverage = 0.5;

    /// <summary>Ожидаемые потери, уже заложенные в базовую ставку продукта: заёмщик грейда A (PD 2%) без обеспечения.</summary>
    public const double ElInBaseRate = 0.02 * LgdUnsecured;

    /// <summary>Надбавка за риск = (EL − EL в базовой ставке) × 1,5: покрытие потерь и плата за капитал под непредвиденные потери.</summary>
    public const double CapitalLoad = 1.5;

    public static decimal MinDscrFor(LoanRequest request) => MinDscr;

    /// <summary>LGD заявки с учётом обеспечения: поручительство закрывает свою долю потерь.</summary>
    public static double Lgd(LoanRequest request) =>
        (request.Collateral ? LgdSecured : LgdUnsecured) * (request.Umbrella ? 1 - UmbrellaCoverage : 1);

    public static double ExpectedLoss(double pd, LoanRequest request) => pd * Lgd(request);

    /// <summary>Решение без человека — если ожидаемые потери в аппетите продукта (EL при PD = MaxPdAuto без обеспечения).</summary>
    public static double MaxElAuto(CreditProduct product) => product.MaxPdAuto * LgdUnsecured;

    /// <summary>Автоматически: PD в пределах рассмотрения и EL в аппетите продукта.</summary>
    public static bool AutoAllowed(CreditProduct product, LoanRequest request, double pd) =>
        pd <= product.MaxPdManual && ExpectedLoss(pd, request) <= MaxElAuto(product) + 1e-9;

    /// <summary>
    /// Без поручительства EL выше аппетита, с ним — в аппетите: поручительство ещё не подтверждено Корпорацией МСП,
    /// поэтому такое решение принимает аналитик, а не движок.
    /// </summary>
    public static bool NeedsGuaranteeCheck(CreditProduct product, LoanRequest request, double pd) =>
        request.Umbrella && AutoAllowed(product, request, pd) && !AutoAllowed(product, request with { Umbrella = false }, pd);

    /// <summary>Рассматриваем вообще: PD не выше порога продукта — поручительство и залог его не сдвигают.</summary>
    public static double MaxPdManual(CreditProduct product, LoanRequest request) => product.MaxPdManual;

    /// <summary>Надбавка за риск по ожидаемым потерям, вверх до 0,25 п. п.</summary>
    public static decimal RiskPremium(double pd, LoanRequest request)
    {
        var premium = Math.Max(0, (ExpectedLoss(pd, request) - ElInBaseRate) * CapitalLoad);
        return Math.Ceiling((decimal)premium * 400m) / 400m;
    }

    /// <summary>Ставка = базовая ставка продукта + надбавка за ожидаемые потери заёмщика.</summary>
    public static decimal RateFor(CreditProduct product, double pd, LoanRequest request) => product.BaseRate + RiskPremium(pd, request);

    /// <summary>
    /// Стрессовая ставка для DSCR и лимита — самая высокая, которую может получить одобренный клиент продукта
    /// (PD на пороге рассмотрения при том же обеспечении), плюс 1 п. п. на рост ставок. Обеспечение снижает LGD,
    /// значит и надбавку за риск: у заявки с залогом или поручительством стрессовая ставка ниже, потолок по DSCR выше.
    /// </summary>
    public static decimal StressRate(CreditProduct product, LoanRequest request) =>
        RateFor(product, product.MaxPdManual, request) + RateShock;

    /// <summary>Рост ставок в стресс-сценарии: и для нового кредита, и для текущих кредитов с плавающей ставкой.</summary>
    public const decimal RateShock = 0.01m;

    /// <summary>
    /// Платёж по текущему кредиту из БКИ в стресс-сценарии. Плавающая ставка вырастет на <see cref="RateShock"/>:
    /// проценты на весь остаток растут на остаток × 1 п. п. / 12. Это верхняя оценка — аннуитет при пересчёте
    /// на оставшийся срок вырастет меньше, а ставку и срок бюро в отчёте не даёт.
    /// </summary>
    public static decimal StressedPayment(BureauLoan loan) =>
        loan.FloatingRate ? loan.MonthlyPayment + Math.Round(loan.Balance * RateShock / 12, 2) : loan.MonthlyPayment;

    /// <summary>Платежи по всем кредитам из БКИ в стресс-сценарии.</summary>
    public static decimal StressedPayments(BureauReport bureau) => bureau.Loans.Sum(StressedPayment);

    /// <summary>
    /// Платёж для DSCR. Кредит — аннуитет по стрессовой ставке. Овердрафт гасится с поступлений, а не графиком:
    /// в поток закладываем проценты за месяц при полностью выбранном лимите и комиссию за лимит / 12.
    /// </summary>
    public static decimal DebtService(CreditProduct product, LoanRequest request, decimal amount, int termMonths) =>
        product.IsRevolving
            ? Math.Round(amount * (StressRate(product, request) + product.LimitFeeRate) / 12, 2)
            : Finance.AnnuityPayment(amount, StressRate(product, request), termMonths);

    /// <summary>Обратная к <see cref="DebtService"/>: какую сумму обслужит заданный платёж.</summary>
    public static decimal AmountForPayment(CreditProduct product, LoanRequest request, decimal payment, int termMonths) =>
        product.IsRevolving
            ? Math.Round(payment * 12 / (StressRate(product, request) + product.LimitFeeRate), 2)
            : Finance.PrincipalForPayment(payment, StressRate(product, request), termMonths);

    // ---------- Безубыточная ставка: та же формула и константы, что в business/model.py ----------

    /// <summary>Стоимость фондирования (FTP): ключевая 14% + 1 п. п. ликвидность.</summary>
    public const decimal FundingRate = 0.15m;

    /// <summary>Капитал под кредитный риск МСБ и требуемая доходность капитала.</summary>
    public const decimal CapitalRatio = 0.12m, CostOfEquity = 0.20m;

    public const decimal ProfitTax = 0.25m;

    /// <summary>Средняя загрузка лимита овердрафта: комиссия берётся с лимита, проценты — с задолженности.</summary>
    public const decimal RevolvingUtilization = 0.35m;

    /// <summary>
    /// Ставка, при которой экономическая прибыль продукта неотрицательна: (ставка − FTP − риск) × (1 − налог) ≥ капитал × доходность.
    /// Риск — стоимость риска продукта через цикл (CostOfRisk), та же, что в NPV бизнес-модели. У овердрафта она от лимита
    /// (к дефолту лимит выбран полностью), а проценты — с задолженности: на задолженность риск / загрузка, комиссия / загрузка.
    /// Операционные затраты (400 ₽ на заявку в год) в формулу не входят: у кредитов это сотые доли процента, у овердрафта
    /// на задолженность 210 тыс. — 0,2 п. п., поэтому база овердрафта 24% при безубыточной 23,3%.
    /// </summary>
    public static decimal BreakevenRate(CreditProduct product)
    {
        var drawn = product.IsRevolving ? RevolvingUtilization : 1;
        var capitalCharge = CapitalRatio * CostOfEquity / (1 - ProfitTax);
        var feeIncome = product.IsRevolving ? product.LimitFeeRate / RevolvingUtilization : 0;
        return FundingRate + product.CostOfRisk / drawn + capitalCharge - feeIncome;
    }

    /// <summary>Совокупный долг клиента — не больше 4 годовых потоков на обслуживание долга (аналог «Долг / EBITDA ≤ 4»).</summary>
    public const decimal MaxDebtToAnnualCfads = 4m;

    /// <summary>Концентрация: всё, что клиент должен нашему банку, — не больше 150 млн ₽ (верхняя граница сегмента МСБ в продуктах).</summary>
    public const decimal MaxClientExposure = 150_000_000m;

    /// <summary>
    /// Совокупный лимит на клиента: сколько ещё можно дать сверх уже имеющегося долга — в БКИ и в нашем банке
    /// (одобренные, принятые и выданные продукты). Не даёт набрать кредитов, которые по отдельности проходят DSCR.
    /// </summary>
    public static decimal ClientLimitLeft(decimal monthlyCfads, decimal bureauDebt, IReadOnlyList<BankExposure> exposures)
    {
        var own = exposures.Sum(e => e.Amount);
        var byDebtLoad = MaxDebtToAnnualCfads * 12 * monthlyCfads - bureauDebt - own;
        return Math.Max(0, Math.Min(byDebtLoad, MaxClientExposure - own));
    }

    /// <summary>Лимит по обороту: овердрафт — до 30% месячного оборота, кредиты — кратно обороту. Обеспечение лимит не расширяет.</summary>
    public static decimal TurnoverCap(CreditProduct product, decimal monthlyTurnover) =>
        monthlyTurnover * product.TurnoverMultiplier;

    /// <summary>Лимит по залогу: не больше LTV × оценочная стоимость. Без залога или без его оценки — не ограничивает.</summary>
    public static decimal CollateralCap(LoanRequest request) =>
        request is { Collateral: true, Pledge: { } pledge } ? RoundDown(pledge.MaxLoan) : decimal.MaxValue;

    /// <summary>
    /// «Зонтичное» поручительство Корпорации МСП не выдаётся при основном ОКВЭД 47 (розничная торговля)
    /// — corpmsp.ru, research/01 §D.4.
    /// </summary>
    public static bool UmbrellaAvailable(CompanyRegistration registration, CreditProduct product) =>
        product.Collateral != CollateralPolicy.Required && !registration.Okved.TrimStart().StartsWith("47", StringComparison.Ordinal);

    /// <summary>Сумма вниз до шага 100 тыс. ₽ — так лимиты выглядят в оферте.</summary>
    public static decimal RoundDown(decimal amount) => Math.Max(0, Math.Floor(amount / 100_000m) * 100_000m);

    /// <summary>
    /// Сроки, которые пробуем при подборе контрпредложения: до двух ближайших более длинных и максимальный срок продукта.
    /// Без максимального срока заявка, которая проходит только на долгом сроке (залоговый кредит на 10 лет), получала бы отказ.
    /// </summary>
    public static IReadOnlyList<int> LongerTerms(CreditProduct product, int requested) =>
        new[] { 12, 24, 36, 48, 60, 84, 120 }
            .Where(t => t > requested && t >= product.MinTerm && t <= product.MaxTerm)
            .Take(2)
            .Append(product.MaxTerm)
            .Where(t => t > requested)
            .Distinct()
            .ToList();
}
