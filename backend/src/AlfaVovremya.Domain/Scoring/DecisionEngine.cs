using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Domain.Scoring;

/// <summary>Стоп-фактор: если сработал — отказ независимо от балла.</summary>
public interface IStopRule
{
    string? Check(ScoringContext ctx);
}

public sealed class LiquidationRule : IStopRule
{
    public string? Check(ScoringContext ctx) =>
        ctx.Borrower.Registration.Status != RegistryStatus.Active ? "Компания в процессе ликвидации" : null;
}

public sealed class BankruptcyRule : IStopRule
{
    public string? Check(ScoringContext ctx) =>
        ctx.Borrower.Flags.Bankrupt ? "ЕФРСБ: в отношении компании ведётся дело о банкротстве" : null;
}

public sealed class AccountsSuspendedRule : IStopRule
{
    public string? Check(ScoringContext ctx) =>
        ctx.Borrower.Flags.AccountsSuspended ? "ФНС приостановила операции по счетам компании" : null;
}

public sealed class CurrentOverdueRule : IStopRule
{
    public string? Check(ScoringContext ctx) =>
        ctx.Borrower.Bureau.OverdueNow ? "Есть текущая просроченная задолженность" : null;
}

/// <summary>Просрочка в нашем банке (J3-R16). В бюро она появится позже, поэтому смотрим на сам кредит.</summary>
public sealed class BankOverdueRule : IStopRule
{
    public string? Check(ScoringContext ctx) =>
        ctx.Exposures.MaxBy(e => e.DaysPastDue) is { DaysPastDue: > 0 } late
            ? $"Просрочка по кредиту {late.Number} в нашем банке: {late.DaysPastDue} дн."
            : null;
}

public sealed class TaxDebtRule : IStopRule
{
    public string? Check(ScoringContext ctx) => ctx.Borrower.Flags.TaxDebt ? "Задолженность перед бюджетом" : null;
}

/// <summary>Исполнительные производства ФССП больше 5% годовой выручки — бизнес уже не справляется с долгами.</summary>
public sealed class EnforcementDebtRule : IStopRule
{
    public const decimal MaxShareOfRevenue = 0.05m;

    public string? Check(ScoringContext ctx)
    {
        var debt = ctx.Borrower.Flags.EnforcementDebt;
        if (debt <= 0) return null;
        var revenue = Math.Max(ctx.Borrower.Statements.RevenueLastYear, ctx.AvgMonthlyTurnover * 12);
        return debt > revenue * MaxShareOfRevenue
            ? $"Долги по исполнительным производствам ФССП: {Text.RubShort(debt)} — больше 5% выручки"
            : null;
    }
}

public sealed class MinBusinessAgeRule : IStopRule
{
    public string? Check(ScoringContext ctx) => ctx.BusinessAgeMonths < ctx.Product.MinBusinessAgeMonths
        ? $"Срок бизнеса {ctx.BusinessAgeMonths} мес. — для продукта «{ctx.Product.Name}» нужно от {ctx.Product.MinBusinessAgeMonths}"
        : null;
}

/// <summary>Один действующий овердрафт на клиента: второй лимит не закрывает разрыв, а наращивает долг.</summary>
public sealed class ExistingOverdraftRule : IStopRule
{
    public string? Check(ScoringContext ctx) =>
        ctx.Product.Code == ProductCode.Overdraft && ctx.Exposures.FirstOrDefault(e => e.Product == ProductCode.Overdraft) is { } existing
            ? $"У компании уже есть овердрафт в банке ({existing.Number}) — второй лимит не выдаём"
            : null;
}

public sealed class CollateralRequiredRule : IStopRule
{
    public string? Check(ScoringContext ctx) =>
        ctx.Product.Collateral == CollateralPolicy.Required && !ctx.Request.Collateral ? "Для продукта обязателен залог" : null;
}

/// <summary>Залога не хватает даже на минимальную сумму продукта: LTV × стоимость ниже минимума.</summary>
public sealed class CollateralCoverageRule : IStopRule
{
    public string? Check(ScoringContext ctx) =>
        ctx.Request is { Collateral: true, Pledge: { } pledge } && CreditPolicy.CollateralCap(ctx.Request) < ctx.Product.MinAmount
            ? $"Залога не хватает: под {pledge.NameAccusative} стоимостью {Text.RubShort(pledge.Value)} банк даёт до {Text.RubShort(CreditPolicy.CollateralCap(ctx.Request))}, а минимальная сумма продукта — {Text.RubShort(ctx.Product.MinAmount)}"
            : null;
}

/// <summary>
/// Движок решений по слоям (research/02 §A.0): стоп-факторы → скоркарта (балл, PD, грейд) → финансовая ёмкость
/// (DSCR) → кредитная политика продукта → контрпредложение перебором сетки «сумма × срок × обеспечение».
/// Модель оценивает риск, решение принимает политика: один и тот же PD даёт разные исходы для разных продуктов.
/// </summary>
public sealed class DecisionEngine(Scorecard scorecard, IReadOnlyList<IStopRule> stopRules, CashflowForecaster forecaster)
{
    public const string PolicyVersion = CreditPolicy.Version;

    public static IReadOnlyList<IStopRule> DefaultStopRules { get; } =
    [
        new LiquidationRule(),
        new BankruptcyRule(),
        new AccountsSuspendedRule(),
        new CurrentOverdueRule(),
        new BankOverdueRule(),
        new TaxDebtRule(),
        new EnforcementDebtRule(),
        new MinBusinessAgeRule(),
        new CollateralRequiredRule(),
        new CollateralCoverageRule(),
        new ExistingOverdraftRule(),
    ];

    public DecisionEngine() : this(Scorecard.Default, DefaultStopRules, new CashflowForecaster())
    {
    }

    public ScorecardModel Model => scorecard.Model;

    /// <param name="ownExposures">
    /// Продукты нашего банка: одобренные, выданные и заявки в работе — их платежи входят в долговую нагрузку.
    /// Заявка в работе на тот же продукт не учитывается: открытая заявка на продукт одна, и расчёт — это она же
    /// (или новая будет отклонена как дубль).
    /// </param>
    public Decision Decide(EnrichmentSnapshot borrower, LoanRequest request, DateOnly today, IReadOnlyList<BankExposure>? ownExposures = null) =>
        Decide(borrower, request, today, ownExposures, checkSecurity: true);

    /// <param name="checkSecurity">Сверить решение с тем же расчётом без залога и поручительства (они со слов клиента).</param>
    private Decision Decide(EnrichmentSnapshot borrower, LoanRequest request, DateOnly today, IReadOnlyList<BankExposure>? ownExposures, bool checkSecurity)
    {
        var exposures = Counted(ownExposures, request.Product);
        var product = ProductCatalog.Get(request.Product);
        var cashflow = forecaster.Build(borrower.Registration.Inn, borrower.Registration.Industry, borrower.Account, today);
        var umbrellaAvailable = CreditPolicy.UmbrellaAvailable(borrower.Registration, product);
        var assessment = new Assessment(
            scorecard,
            borrower,
            product,
            Finance.MonthsBetween(borrower.Registration.RegisteredAt, today),
            cashflow,
            DebtCapacity.ConservativeCfads(
                DebtCapacity.MonthlyCfads(cashflow.AverageMonthlyTurnover, scorecard.Model.MarginFor(borrower.Registration.Industry)),
                DebtCapacity.MonthlyCfadsByAccount(borrower.Account, borrower.Bureau.MonthlyPayments)),
            exposures);

        var effective = request with { Umbrella = request.Umbrella && umbrellaAvailable };
        var asked = assessment.Evaluate(effective);
        var stopFactors = stopRules.Select(r => r.Check(asked.Context)).OfType<string>().ToList();
        var maxByDscr = assessment.MaxAmountByDscr(effective);
        var cap = assessment.Cap(effective);
        decimal? maxByCollateral = effective is { Collateral: true, Pledge: not null } ? CreditPolicy.CollateralCap(effective) : null;

        Outcome outcome;
        Offer? offer = null;
        IReadOnlyList<Alternative> alternatives = [];
        var limit = cap;
        ManualReason? manualReason = null;
        LimitReason? limitReason = null;
        Alternative? offered = null;
        if (stopFactors.Count > 0)
        {
            outcome = Outcome.Rejected;
            limit = 0;
        }
        else if (effective.Amount <= cap && asked.Score.Pd <= CreditPolicy.MaxPdManual(product, effective))
        {
            manualReason = ManualReasonFor(product, effective, asked.Score.Pd, exposures.Sum(e => e.Amount));
            outcome = manualReason is null ? Outcome.Approved : Outcome.ManualReview;
            offer = MakeOffer(product, effective.Amount, effective.TermMonths, CreditPolicy.RateFor(product, asked.Score.Pd, effective));
        }
        else
        {
            var variants = assessment.CounterOffers(effective, umbrellaAvailable);
            var main = variants.FirstOrDefault();
            // Лимит — сколько проходит на запрошенных сроке и обеспечении (радар берёт именно его)
            limit = variants.FirstOrDefault(v => v.Alternative.Offer.TermMonths == effective.TermMonths && v.Alternative.Umbrella == effective.Umbrella)?.Alternative.Offer.Amount ?? 0;
            offer = main?.Alternative.Offer;
            offered = main?.Alternative;
            limitReason = assessment.LimitedBy(effective, limit);
            // Принятая контроферта ведёт к выдаче без человека — она проходит те же проверки, что одобрение.
            // Основной вариант не прошёл бы авторешение — заявку смотрит аналитик, варианты — подсказка ему.
            // Прошёл — клиенту показываем только варианты, которые тоже проходят авторешение
            manualReason = main?.Reason is { } reason ? reason with { CounterOffer = true } : null;
            outcome = main is null ? Outcome.Rejected : manualReason is null ? Outcome.CounterOffer : Outcome.ManualReview;
            // Основной вариант — это и есть оферта: среди «других вариантов» его не повторяем (J16, баг 4)
            alternatives = variants.Where(v => v != main && (manualReason is not null || v.Reason is null)).Select(v => v.Alternative).ToList();
        }
        // Выписка другого банка, которая не сходится с отчётностью, — повод для аналитика, а не для автоматической выдачи
        if (outcome is Outcome.Approved or Outcome.CounterOffer && StatementMismatch(borrower) is { } mismatch)
        {
            outcome = Outcome.ManualReview;
            manualReason = mismatch;
        }
        // Залог и поручительство — со слов клиента: решение, которое держится на них, проверяет аналитик
        if (checkSecurity && outcome is Outcome.Approved or Outcome.CounterOffer
            && SecurityDependence(borrower, effective, product, today, ownExposures, outcome, offer, limit) is { } dependence)
        {
            dependence = dependence with { CounterOffer = outcome == Outcome.CounterOffer };
            outcome = Outcome.ManualReview;
            manualReason = dependence;
        }

        // Совет про поручительство — только с тем, что оно правда даёт этой заявке: ставку ниже или сумму больше.
        // Сравниваем с тем, что клиенту предложено (оферта), а не с запрошенной суммой, которая не проходит
        UmbrellaGain? umbrellaGain = null;
        if (!effective.Umbrella && umbrellaAvailable && outcome is Outcome.CounterOffer or Outcome.ManualReview)
        {
            var basis = offer is null ? effective : effective with { Amount = offer.Amount, TermMonths = offer.TermMonths };
            var guaranteed = basis with { Umbrella = true };
            var rate = offer?.Rate ?? CreditPolicy.RateFor(product, asked.Score.Pd, basis);
            var rateWith = CreditPolicy.RateFor(product, assessment.Evaluate(guaranteed).Score.Pd, guaranteed);
            var capWith = assessment.Cap(effective with { Umbrella = true });
            umbrellaGain = new UmbrellaGain(
                rateWith < rate ? (rate, rateWith) : null,
                effective.Amount > limit && capWith > limit ? Math.Min(capWith, effective.Amount) : null);
        }

        return new Decision(
            outcome,
            asked.Score.Score,
            asked.Score.Grade,
            asked.Score.Reasons.OrderByDescending(r => Math.Abs(r.Points)).ToList(),
            stopFactors,
            limit,
            offer,
            AdviceFor(outcome, asked, stopFactors, effective, umbrellaAvailable, offer, manualReason, request.Umbrella, umbrellaGain, maxByDscr, exposures, limitReason, alternatives.Count > 0),
            PolicyVersion,
            DecisionMaker.Auto,
            Math.Round(asked.Score.Pd, 4),
            Math.Round(asked.Context.Dscr, 2),
            maxByDscr,
            scorecard.Model.Version,
            alternatives,
            MaxAmountByCollateral: maxByCollateral,
            UmbrellaHelps: umbrellaGain is { Rate: not null } or { Amount: not null },
            LimitReason: limitReason,
            OfferPd: offered?.Pd,
            OfferDscr: offered?.Dscr,
            Breakdown: assessment.Breakdown(effective));
    }

    /// <summary>
    /// Оферта. У кредита — аннуитетный платёж и переплата за срок. У овердрафта графика нет: проценты только за дни
    /// в минусе, поэтому платёж — проценты за месяц при полностью выбранном лимите плюс комиссия за лимит,
    /// переплата — за срок при том же условии.
    /// </summary>
    public static Offer MakeOffer(CreditProduct product, decimal amount, int termMonths, decimal rate)
    {
        if (product.IsRevolving)
        {
            var interest = Math.Round(amount * rate / 12, 2);
            var feePerYear = Math.Round(amount * product.LimitFeeRate, 2);
            var feePerMonth = Math.Round(feePerYear / 12, 2);
            return new Offer(amount, termMonths, rate, interest + feePerMonth,
                Math.Round((amount * rate + feePerYear) * termMonths / 12, 2), feePerYear, feePerMonth);
        }
        var payment = Finance.AnnuityPayment(amount, rate, termMonths);
        return new Offer(amount, termMonths, rate, payment, Math.Round(payment * termMonths - amount, 2));
    }

    private sealed record Evaluation(ScoringContext Context, ScoreResult Score);

    /// <summary>Почему решение не может принять движок. CounterOffer — причина относится к контрпредложению, а не к запросу.</summary>
    private sealed record ManualReason(string Text, bool Guarantee = false, bool CounterOffer = false);

    private sealed record Variant(Alternative Alternative, ManualReason? Reason);

    /// <summary>Во сколько раз поступления по выписке могут превышать выручку по отчётности, пока это правдоподобно.</summary>
    public const decimal MaxStatementToRevenue = 1.3m;

    /// <summary>
    /// Поступления по выписке другого банка за год больше выручки по ГИР БО или декларации ИП в 1,3 раза и больше:
    /// выписку могли собрать из транзитных или своих же денег. Без отчётности (молодой бизнес) сверять не с чем.
    /// </summary>
    private static ManualReason? StatementMismatch(EnrichmentSnapshot borrower)
    {
        if (borrower.Account.MonthlyCfads is null) return null;
        // Молодой бизнес без ГИР БО и декларации: поток держится только на выписке, сверить её не с чем
        if (borrower.Statements.RevenueLastYear <= 0)
            return new("нет отчётности для сверки выписки — аналитик проверит выписку по первичным документам");
        // Выручка в отчётности — без НДС, поступления на счёт у плательщика НДС — с НДС; на УСН — как есть
        var annual = Math.Round(borrower.Account.AnnualIncome() / (borrower.Statements.VatPayer ? 1 + VatRate : 1), 2);
        if (annual <= borrower.Statements.RevenueLastYear * MaxStatementToRevenue) return null;
        var source = borrower.Registration.Form == "ИП" ? "по декларации" : "по отчётности ГИР БО";
        var vat = borrower.Statements.VatPayer ? " без НДС" : "";
        return new($"поступления по выписке за год{vat} ({Text.RubShort(annual)}) больше выручки {source} ({Text.RubShort(borrower.Statements.RevenueLastYear)}) больше чем на 30% — аналитик сверит выписку");
    }

    /// <summary>НДС с 2026 года — 22%.</summary>
    private const decimal VatRate = 0.22m;

    /// <summary>
    /// От чего из неподтверждённого обеспечения зависит решение: тот же расчёт без поручительства и без необязательного
    /// залога. Отличается исход, сумма, ставка или лимит — решение держится на словах клиента. У залогового продукта залог
    /// и так проверяет аналитик (лимит авторешения 0), поэтому залог там не сверяется.
    /// </summary>
    private ManualReason? SecurityDependence(EnrichmentSnapshot borrower, LoanRequest request, CreditProduct product, DateOnly today,
        IReadOnlyList<BankExposure>? ownExposures, Outcome outcome, Offer? offer, decimal limit)
    {
        bool Differs(LoanRequest without)
        {
            var plain = Decide(borrower, without, today, ownExposures, checkSecurity: false);
            return plain.Outcome != outcome || plain.Offer?.Amount != offer?.Amount || plain.Offer?.Rate != offer?.Rate || plain.Limit != limit;
        }

        var guarantee = request.Umbrella && Differs(request with { Umbrella = false });
        var pledge = request.Collateral && product.Collateral == CollateralPolicy.Optional && Differs(request with { Collateral = false, Pledge = null });
        var what = (guarantee, pledge) switch
        {
            (true, true) => "залога и поручительства",
            (true, false) => "поручительства",
            (false, true) => "залога",
            _ => null,
        };
        return what is null ? null : new ManualReason($"решение зависит от {what} — нужна проверка", Guarantee: guarantee && !pledge);
    }

    /// <summary>
    /// Обязательства клиента в банке, которые учитывает решение по продукту: одобренные и выданные продукты и заявки
    /// в работе на другие продукты. Заявка в работе на тот же продукт — та же сделка, её не считаем.
    /// </summary>
    public static IReadOnlyList<BankExposure> Counted(IEnumerable<BankExposure>? own, ProductCode product) =>
        (own ?? []).Where(e => !(e.InProgress && e.Product == product)).ToList();

    /// <summary>
    /// Решение без человека невозможно: сумма выше лимита авторешения (вместе с обязательствами клиента в банке —
    /// лимит на клиента, а не на заявку), EL выше аппетита или нужно подтвердить поручительство.
    /// </summary>
    private static ManualReason? ManualReasonFor(CreditProduct product, LoanRequest request, double pd, decimal ownDebt)
    {
        if (request.Amount > product.AutoDecisionLimit)
            return new(product.AutoDecisionLimit == 0
                ? $"по продукту «{product.Name}» каждую сделку смотрит аналитик"
                : $"сумма {Text.RubShort(request.Amount)} выше лимита автоматического решения по продукту — {Text.RubShort(product.AutoDecisionLimit)}");
        if (ownDebt + request.Amount > product.AutoDecisionLimit)
            return new($"вместе с текущими обязательствами клиента в банке ({Text.RubShort(ownDebt)}) — {Text.RubShort(ownDebt + request.Amount)}, "
                + $"это выше лимита автоматического решения по продукту — {Text.RubShort(product.AutoDecisionLimit)}");
        if (CreditPolicy.NeedsGuaranteeCheck(product, request, pd))
            return new("решение зависит от поручительства Корпорации МСП", Guarantee: true);
        if (!CreditPolicy.AutoAllowed(product, request, pd))
            return new("ожидаемые потери по заявке выше границы автоматического решения");
        return null;
    }

    /// <summary>Оценка одного заёмщика при разных параметрах кредита: всё, что не зависит от суммы и срока, считается один раз.</summary>
    private sealed class Assessment(
        Scorecard scorecard,
        EnrichmentSnapshot borrower,
        CreditProduct product,
        int businessAgeMonths,
        CashflowForecast cashflow,
        decimal cfads,
        IReadOnlyList<BankExposure> exposures)
    {
        // Как в ScoringContext.ExistingPayments: плавающие ставки из БКИ — со стрессом
        private readonly decimal _existingPayments = CreditPolicy.StressedPayments(borrower.Bureau) + exposures.Sum(e => e.MonthlyPayment);

        private const int MaxAlternatives = 3;

        public Evaluation Evaluate(LoanRequest request)
        {
            var payment = CreditPolicy.DebtService(product, request, request.Amount, request.TermMonths);
            var ctx = new ScoringContext(borrower, product, request, businessAgeMonths, cashflow, payment, cfads, exposures);
            return new Evaluation(ctx, scorecard.Evaluate(ctx));
        }

        public decimal MaxAmountByDscr(LoanRequest request)
        {
            var payment = DebtCapacity.MaxNewPayment(cfads, _existingPayments, CreditPolicy.MinDscrFor(request));
            return CreditPolicy.RoundDown(CreditPolicy.AmountForPayment(product, request, payment, request.TermMonths));
        }

        /// <summary>Потолок суммы: максимум продукта, кратность обороту, DSCR не ниже порога, совокупный лимит на клиента и LTV залога.</summary>
        public decimal Cap(LoanRequest request) => CreditPolicy.RoundDown(Ceilings(request).Min(c => c.Amount));

        /// <summary>Потолки суммы; при равенстве называем тот, что выше в списке.</summary>
        private IReadOnlyList<(LimitedBy By, decimal Amount)> Ceilings(LoanRequest request) =>
        [
            (Scoring.LimitedBy.Cashflow, MaxAmountByDscr(request)),
            (Scoring.LimitedBy.Turnover, CreditPolicy.TurnoverCap(product, cashflow.AverageMonthlyTurnover)),
            (Scoring.LimitedBy.Collateral, CreditPolicy.CollateralCap(request)),
            (Scoring.LimitedBy.ClientLimit, CreditPolicy.ClientLimitLeft(cfads, borrower.Bureau.TotalDebt, exposures)),
            (Scoring.LimitedBy.ProductMax, product.MaxAmount),
        ];

        /// <summary>Сроки для таблицы «лимит по сроку»: стандартные в границах продукта и запрошенный.</summary>
        private static readonly int[] LadderTerms = [6, 12, 24, 36, 48, 60, 84, 120];

        /// <summary>Разбор лимита для клиента: каждый потолок с исходными цифрами, потолок по срокам и граница авторешения.</summary>
        public LimitBreakdown Breakdown(LoanRequest request)
        {
            var ceilings = Ceilings(request);
            var cap = Cap(request);
            var minDscr = CreditPolicy.MinDscrFor(request);
            var payment = DebtCapacity.MaxNewPayment(cfads, _existingPayments, minDscr);
            var own = exposures.Sum(e => e.Amount);
            var items = ceilings
                .Where(c => c.Amount < decimal.MaxValue)
                .Select(c => new LimitCeiling(c.By, CreditPolicy.RoundDown(c.Amount), BasisOf(c.By, request, payment, own)))
                .ToList();
            var terms = LadderTerms.Append(request.TermMonths).Where(t => t >= product.MinTerm && t <= product.MaxTerm).Distinct().Order();
            var byTerm = terms.Select(t => new TermLimit(t, Cap(request with { TermMonths = t }))).ToList();
            var autoLimit = Math.Min(CreditPolicy.RoundDown(Math.Max(0, product.AutoDecisionLimit - own)), cap);
            return new LimitBreakdown(items, ceilings.MinBy(c => c.Amount).By, cap, byTerm, product.AutoDecisionLimit, own,
                autoLimit < product.MinAmount ? 0 : autoLimit, Applications.LoanApplication.FourEyesThreshold,
                Math.Round(cfads, 0), Math.Round(_existingPayments, 0), Math.Round(payment, 0), CreditPolicy.StressRate(product, request), minDscr);
        }

        private string BasisOf(LimitedBy by, LoanRequest request, decimal payment, decimal own) => by switch
        {
            Scoring.LimitedBy.Cashflow => product.IsRevolving
                ? $"Бизнес зарабатывает на платежи {Text.RubShort(cfads)} в месяц, уже платит по кредитам {Text.RubShort(_existingPayments)}. "
                  + $"С запасом ×{Text.Ratio((double)CreditPolicy.MinDscrFor(request))} на новый лимит остаётся {Text.RubShort(payment)} в месяц — "
                  + $"столько стоят проценты по стресс-ставке {Text.Percent((double)CreditPolicy.StressRate(product, request))} и комиссия при полностью выбранном лимите"
                : $"Бизнес зарабатывает на платежи {Text.RubShort(cfads)} в месяц, уже платит по кредитам {Text.RubShort(_existingPayments)}. "
                  + $"С запасом ×{Text.Ratio((double)CreditPolicy.MinDscrFor(request))} на новый платёж остаётся {Text.RubShort(payment)} в месяц — "
                  + $"такой платёж по стресс-ставке {Text.Percent((double)CreditPolicy.StressRate(product, request))} на {request.TermMonths} мес. обслуживает эту сумму",
            Scoring.LimitedBy.Turnover => product.IsRevolving
                ? $"{Text.Percent((double)product.TurnoverMultiplier)} среднего месячного оборота ({Text.RubShort(cashflow.AverageMonthlyTurnover)}): овердрафт гасится с поступлений"
                : $"{Text.Ratio((double)product.TurnoverMultiplier)} среднего месячного оборота ({Text.RubShort(cashflow.AverageMonthlyTurnover)}) — долг соразмерен бизнесу",
            Scoring.LimitedBy.Collateral =>
                $"{Text.Percent((double)request.Pledge!.MaxLtv)} оценки залога ({Text.RubShort(request.Pledge.Value)}): дисконт на случай, если залог придётся продать",
            Scoring.LimitedBy.ClientLimit =>
                $"Весь долг клиента — не больше 4 годовых потоков ({Text.RubShort(CreditPolicy.MaxDebtToAnnualCfads * 12 * cfads)}) и не больше "
                + $"{Text.RubShort(CreditPolicy.MaxClientExposure)} в нашем банке; уже есть: в других банках {Text.RubShort(borrower.Bureau.TotalDebt)}, у нас {Text.RubShort(own)}",
            _ => $"«{product.Name}» — от {Text.RubShort(product.MinAmount)} до {Text.RubShort(product.MaxAmount)}",
        };

        /// <summary>Что не дало запрошенную сумму: наименьший потолок, а если сумма в потолке (или лимит ниже него) — оценка риска.</summary>
        public LimitReason LimitedBy(LoanRequest request, decimal limit)
        {
            var cap = Cap(request);
            var by = limit < cap && limit < request.Amount ? Scoring.LimitedBy.Risk : Ceilings(request).MinBy(c => c.Amount).By;
            // Лимит меньше минимума продукта тоже даёт 0: причина — потолок, а не риск
            if (cap < product.MinAmount) by = Ceilings(request).MinBy(c => c.Amount).By;
            return new LimitReason(by, by switch
            {
                Scoring.LimitedBy.Cashflow => $"свободный поток бизнеса: он должен покрывать все платежи по кредитам с запасом от ×{Text.Ratio((double)CreditPolicy.MinDscr)}",
                Scoring.LimitedBy.Turnover when product.IsRevolving => $"лимит овердрафта — до {Text.Percent((double)product.TurnoverMultiplier)} месячного оборота",
                Scoring.LimitedBy.Turnover => $"лимит по обороту — до {Text.Ratio((double)product.TurnoverMultiplier)} месячного оборота",
                Scoring.LimitedBy.Collateral => $"стоимость залога: под {request.Pledge!.NameAccusative} банк даёт до {Text.Percent((double)request.Pledge.MaxLtv)} оценки",
                Scoring.LimitedBy.ClientLimit => "совокупный лимит на клиента: учитываем кредиты в банках и открытые заявки",
                Scoring.LimitedBy.ProductMax => $"максимум продукта — {Text.RubShort(product.MaxAmount)}",
                _ => "оценка риска: на большей сумме она выше, чем допускает продукт",
            });
        }

        /// <summary>Наибольшая сумма не больше запрошенной, которая проходит и по потолку, и по PD.</summary>
        public Evaluation? Feasible(LoanRequest request)
        {
            var amount = CreditPolicy.RoundDown(Math.Min(request.Amount, Cap(request)));
            while (amount >= product.MinAmount)
            {
                var evaluation = Evaluate(request with { Amount = amount });
                if (evaluation.Score.Pd <= CreditPolicy.MaxPdManual(product, request)) return evaluation;
                var next = CreditPolicy.RoundDown(amount * 0.9m);
                amount = next < amount ? next : amount - 100_000m;
            }
            return null;
        }

        public IReadOnlyList<Variant> CounterOffers(LoanRequest request, bool umbrellaAvailable)
        {
            var found = new List<Variant>();

            void Try(LoanRequest variant, Func<decimal, string> title)
            {
                if (Feasible(variant) is not { } e) return;
                var r = e.Context.Request;
                var rate = CreditPolicy.RateFor(product, e.Score.Pd, r);
                found.Add(new Variant(
                    new Alternative(title(r.Amount), MakeOffer(product, r.Amount, r.TermMonths, rate), r.Umbrella, Math.Round(e.Score.Pd, 4), Math.Round(e.Context.Dscr, 2)),
                    ManualReasonFor(product, r, e.Score.Pd, exposures.Sum(x => x.Amount))));
            }

            Try(request, a => $"{Text.RubShort(a)} на {request.TermMonths} мес.");
            foreach (var term in CreditPolicy.LongerTerms(product, request.TermMonths))
                Try(request with { TermMonths = term }, a => a == request.Amount ? $"Вся сумма на {term} мес." : $"{Text.RubShort(a)} на {term} мес.");
            if (!request.Umbrella && umbrellaAvailable)
                Try(request with { Umbrella = true }, a => $"{Text.RubShort(a)} с поручительством Корпорации МСП");

            // Вариант имеет смысл, только если даёт больше денег, чем основной (на запрошенных условиях)
            var main = found.FirstOrDefault(v => v.Alternative.Offer.TermMonths == request.TermMonths && v.Alternative.Umbrella == request.Umbrella);
            // Отбираем самые денежные варианты, а показываем по возрастанию срока: основной (запрошенный срок) — первым
            return found
                .Where(v => v == main || main is null || v.Alternative.Offer.Amount > main.Alternative.Offer.Amount)
                .OrderByDescending(v => v == main)
                .ThenByDescending(v => v.Alternative.Offer.Amount)
                .Take(MaxAlternatives)
                .OrderByDescending(v => v == main)
                .ThenBy(v => v.Alternative.Offer.TermMonths)
                .ThenBy(v => v.Alternative.Umbrella)
                .ToList();
        }
    }

    /// <summary>Что даёт поручительство: ставка без и с ним (если ниже) и сумма, до которой с ним можно взять (если больше лимита).</summary>
    private sealed record UmbrellaGain((decimal Without, decimal With)? Rate, decimal? Amount);

    /// <param name="request">Заявка с учётом доступности поручительства.</param>
    /// <param name="umbrellaAsked">Клиент просил поручительство (даже если для продукта его нет).</param>
    /// <param name="umbrellaGain">Что даст поручительство, которого в заявке нет: ставка ниже и (или) сумма больше.</param>
    private static List<string> AdviceFor(Outcome outcome, Evaluation asked, List<string> stopFactors, LoanRequest request, bool umbrellaAvailable, Offer? offer, ManualReason? manual, bool umbrellaAsked,
        UmbrellaGain? umbrellaGain, decimal maxByDscr, IReadOnlyList<BankExposure> exposures, LimitReason? limitReason, bool hasAlternatives)
    {
        var ctx = asked.Context;
        var advice = new List<string>();
        if (exposures.MaxBy(e => e.DaysPastDue) is { DaysPastDue: > 0 } late)
            advice.Add($"Погасите просрочку по кредиту {late.Number} в разделе «Мои кредиты» — после этого заявку можно подать снова.");
        if (stopFactors.Any(s => s.StartsWith("Срок бизнеса", StringComparison.Ordinal)))
        {
            var wait = ctx.Product.MinBusinessAgeMonths - ctx.BusinessAgeMonths;
            var overdraft = ProductCatalog.Get(ProductCode.Overdraft);
            var alt = ctx.Product.Code != ProductCode.Overdraft && ctx.BusinessAgeMonths >= overdraft.MinBusinessAgeMonths
                ? $" Или попробуйте овердрафт: для него хватает {overdraft.MinBusinessAgeMonths} месяцев."
                : "";
            advice.Add($"Вернитесь через {wait} мес. — мы напомним в ленте.{alt}");
        }
        if (outcome == Outcome.CounterOffer && offer is not null)
            advice.Add($"На запрошенных условиях не проходит, но можем дать {Text.RubShort(offer.Amount)} на {offer.TermMonths} мес. Сумму ограничивает {limitReason!.Text}."
                + (hasAlternatives ? " Ниже — другие варианты, которые проходят по политике банка." : ""));
        // Причина — та, что сработала: если поток уже занят своими кредитами и заявками, «возьмите меньше» не поможет
        var minimum = ProductCatalog.Get(request.Product).MinAmount;
        if (maxByDscr < minimum && exposures.Count > 0 && stopFactors.Count == 0)
            advice.Add($"Свободный поток бизнеса уже занят платежами по вашим кредитам и заявкам в банке ({string.Join(", ", exposures.Select(e => e.Number))}). "
                       + "Новый кредит станет возможен, когда одна из заявок решится или закроется, — или увеличьте срок у текущей.");
        else if (maxByDscr < minimum && stopFactors.Count == 0)
            advice.Add("Даже минимальная сумма продукта не проходит по потоку бизнеса: снизьте текущие долги или вернитесь, когда вырастут поступления.");
        else if (asked.Score.Reasons.Any(r => r.Code is "DSCR_LOW" or "DSCR_THIN"))
            advice.Add("Платёж съедает почти весь свободный поток бизнеса: возьмите меньше, на более долгий срок или снизьте текущие долги.");
        if (request is { Collateral: true, Pledge: { } pledge } && request.Amount > CreditPolicy.CollateralCap(request) && stopFactors.Count == 0)
            advice.Add($"Сумму ограничивает залог: под {pledge.NameAccusative} банк даёт до {pledge.MaxLtv:P0} оценочной стоимости — {Text.RubShort(CreditPolicy.CollateralCap(request))}. Чтобы получить больше, добавьте залог.");
        if (request is { Collateral: true, Pledge: null })
            advice.Add($"Укажите вид и оценочную стоимость залога: под недвижимость банк даёт до {Pledge.MaxLtvRealEstate:P0} стоимости, под оборудование — до {Pledge.MaxLtvEquipment:P0}. Пока расчёт без учёта залога предварительный.");
        if (asked.Score.Reasons.Any(r => r.Code == "MASS_ADDRESS"))
            advice.Add("Подтвердите фактический адрес: договор аренды снимет флаг ФНС.");
        // Срок — из продукта: залоговый аналитик смотрит дольше (проверка залога), чем остальные
        var reviewTime = ProductCatalog.Get(request.Product).ReviewTime;
        if (outcome == Outcome.ManualReview && manual is not null)
            advice.Add(manual switch
            {
                { Guarantee: true } => $"Решение зависит от поручительства Корпорации МСП: аналитик подтвердит его и вернётся с ответом, обычно {reviewTime}.",
                { CounterOffer: true } when offer is not null =>
                    $"На запрошенных условиях не проходит: сумму ограничивает {limitReason!.Text}. Можно {Text.RubShort(offer.Amount)} на {offer.TermMonths} мес., но такое решение принимает кредитный аналитик: {manual.Text}. Обычно это занимает {reviewTime}.",
                _ => $"Заявку смотрит кредитный аналитик: {manual.Text}. Обычно это занимает {reviewTime}.",
            });
        if (umbrellaAsked && !umbrellaAvailable)
            advice.Add("Поручительство Корпорации МСП недоступно для этого продукта или при основном ОКВЭД 47 — посчитали без него.");
        else if (umbrellaGain is { Rate: var rate, Amount: var amount } && (rate is not null || amount is not null))
        {
            var gains = new List<string>();
            if (amount is { } more) gains.Add($"можно взять до {Text.RubShort(more)}");
            if (rate is var (without, with)) gains.Add($"ставка {Text.Percent((double)with)} вместо {Text.Percent((double)without)}");
            advice.Add($"Зонтичное поручительство Корпорации МСП закрывает половину риска банка: с ним {string.Join(", ", gains)}. "
                + "За поручительство Корпорация МСП берёт комиссию (обычно 0,5–1,25% в год от его суммы), решение с ним подтверждает аналитик.");
        }
        return advice;
    }
}
