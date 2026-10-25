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
        ctx.Product.Collateral == CollateralPolicy.Required && (!ctx.Request.Collateral || ctx.Request.CollateralValue is not > 0)
            ? "Для продукта обязателен залог с оценочной стоимостью"
            : null;
}

/// <summary>
/// Движок решений по слоям (research/02 §A.0): стоп-факторы → скоркарта (балл, PD, грейд) → финансовая ёмкость
/// (DSCR, LTV) → кредитная политика продукта (ожидаемые потери EL = PD × LGD) → контрпредложение перебором сетки
/// «сумма × срок × обеспечение». Модель оценивает риск, решение принимает политика: один и тот же PD даёт разные
/// исходы для разных продуктов и обеспечения.
/// </summary>
public sealed class DecisionEngine(Scorecard scorecard, IReadOnlyList<IStopRule> stopRules, CashflowForecaster forecaster)
{
    public static string PolicyVersion => CreditPolicy.Version;

    public static IReadOnlyList<IStopRule> DefaultStopRules { get; } =
    [
        new LiquidationRule(),
        new BankruptcyRule(),
        new AccountsSuspendedRule(),
        new CurrentOverdueRule(),
        new TaxDebtRule(),
        new EnforcementDebtRule(),
        new MinBusinessAgeRule(),
        new CollateralRequiredRule(),
        new ExistingOverdraftRule(),
    ];

    public DecisionEngine() : this(Scorecard.Default, DefaultStopRules, new CashflowForecaster())
    {
    }

    public ScorecardModel Model => scorecard.Model;

    /// <param name="ownExposures">Уже одобренные и выданные продукты нашего банка: их платежи входят в долговую нагрузку.</param>
    public Decision Decide(EnrichmentSnapshot borrower, LoanRequest request, DateOnly today, IReadOnlyList<BankExposure>? ownExposures = null)
    {
        var exposures = ownExposures ?? [];
        var product = ProductCatalog.Get(request.Product);
        var cashflow = forecaster.Build(borrower.Registration.Inn, borrower.Registration.Industry, borrower.Account, today);
        var umbrella = CreditPolicy.Umbrella(borrower.Registration, borrower.Sme, product);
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

        var effective = request with { Umbrella = request.Umbrella && umbrella.Available };
        var asked = assessment.Evaluate(effective);
        var stopFactors = stopRules.Select(r => r.Check(asked.Context)).OfType<string>().ToList();
        var maxByDscr = assessment.MaxAmountByDscr(effective);
        var cap = assessment.Cap(effective);

        Outcome outcome;
        Offer? offer = null;
        IReadOnlyList<Alternative> alternatives = [];
        var chosen = asked;
        RequestedAssessment? requested = null;
        var limit = cap;
        if (stopFactors.Count > 0)
        {
            outcome = Outcome.Rejected;
            limit = 0;
        }
        else if (effective.Amount <= cap && CreditPolicy.WithinManual(product, asked.Score.Pd, asked.Lgd))
        {
            outcome = effective.Amount > product.AutoDecisionLimit || !CreditPolicy.WithinAuto(product, asked.Score.Pd, asked.Lgd)
                ? Outcome.ManualReview
                : Outcome.Approved;
            offer = MakeOffer(product, effective.Amount, effective.TermMonths, CreditPolicy.RateFor(product, asked.Score.Grade, effective));
        }
        else
        {
            alternatives = assessment.CounterOffers(effective, umbrella.Available);
            var main = alternatives.FirstOrDefault();
            outcome = main is null ? Outcome.Rejected : Outcome.CounterOffer;
            offer = main?.Offer;
            // Лимит — сколько проходит на запрошенных сроке и обеспечении (радар берёт именно его)
            limit = alternatives.FirstOrDefault(a => a.Offer.TermMonths == effective.TermMonths && a.Umbrella == effective.Umbrella)?.Offer.Amount ?? 0;
            if (main is not null)
            {
                // Балл, PD, грейд и причины в паспорте — для того, что банк предлагает; запрошенное — отдельно
                chosen = assessment.Evaluate(effective with { Amount = main.Offer.Amount, TermMonths = main.Offer.TermMonths, Umbrella = main.Umbrella });
                requested = new RequestedAssessment(effective.Amount, effective.TermMonths, asked.Score.Score, asked.Score.Grade, Math.Round(asked.Score.Pd, 4), Math.Round(asked.Context.Dscr, 2));
            }
        }

        return new Decision(
            outcome,
            chosen.Score.Score,
            chosen.Score.Grade,
            chosen.Score.Reasons.OrderByDescending(r => Math.Abs(r.Points)).ToList(),
            stopFactors,
            limit,
            offer,
            AdviceFor(outcome, asked, stopFactors, request, umbrella, offer, cap),
            PolicyVersion,
            DecisionMaker.Auto,
            Math.Round(chosen.Score.Pd, 4),
            Math.Round(chosen.Context.Dscr, 2),
            maxByDscr,
            scorecard.Model.Version,
            alternatives,
            Math.Round(chosen.Lgd, 3),
            Math.Round(chosen.Score.Pd * chosen.Lgd, 4),
            requested,
            ConditionsFor(borrower, outcome));
    }

    /// <summary>Оферта: у кредита — аннуитетный график, у овердрафта — проценты только за дни в минусе.</summary>
    public static Offer MakeOffer(CreditProduct product, decimal amount, int termMonths, decimal rate)
    {
        if (product.IsRevolving)
        {
            var monthInterest = Math.Round(amount * rate / 12, 2);
            return new Offer(amount, termMonths, rate, monthInterest, 0, Revolving: true, DailyInterest: Math.Round(amount * rate / 365, 2));
        }
        var payment = Finance.AnnuityPayment(amount, rate, termMonths);
        return new Offer(amount, termMonths, rate, payment, Math.Round(payment * termMonths - amount, 2));
    }

    public static Offer MakeOffer(ProductCode product, decimal amount, int termMonths, decimal rate) =>
        MakeOffer(ProductCatalog.Get(product), amount, termMonths, rate);

    private static IReadOnlyList<string> ConditionsFor(EnrichmentSnapshot borrower, Outcome outcome) =>
        outcome != Outcome.Rejected && !borrower.Account.HasStatements
            ? ["Решение предварительное: банк не видит обороты по вашему счёту. Понадобится выписка из вашего банка за последние 6 месяцев — после неё условия подтвердятся или пересчитаются."]
            : [];

    private sealed record Evaluation(ScoringContext Context, ScoreResult Score, double Lgd, decimal StressRate);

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
        private readonly decimal _existingPayments = CreditPolicy.StressedBureauPayments(borrower.Bureau) + exposures.Sum(e => e.MonthlyPayment);

        private const int MaxAlternatives = 3;

        /// <summary>
        /// Платёж для DSCR — по стрессовой ставке своего грейда. Грейд зависит от DSCR, поэтому уточняем итерациями:
        /// начинаем с A и пересчитываем, пока грейд не перестанет ухудшаться (не больше 4 шагов).
        /// </summary>
        public Evaluation Evaluate(LoanRequest request)
        {
            var grade = RiskClass.A;
            Evaluation? evaluation = null;
            for (var step = 0; step < 4; step++)
            {
                var stress = CreditPolicy.StressRate(product, grade, request);
                var payment = CreditPolicy.DebtService(product, request.Amount, request.TermMonths, stress);
                var ctx = new ScoringContext(borrower, product, request, businessAgeMonths, cashflow, payment, cfads, exposures);
                evaluation = new Evaluation(ctx, scorecard.Evaluate(ctx), CreditPolicy.Lgd(request), stress);
                if (evaluation.Score.Grade <= grade) break;
                grade = evaluation.Score.Grade;
            }
            return evaluation!;
        }

        public decimal MaxAmountByDscr(LoanRequest request)
        {
            var payment = DebtCapacity.MaxNewPayment(cfads, _existingPayments, CreditPolicy.MinDscr);
            return CreditPolicy.RoundDown(CreditPolicy.PrincipalFor(product, payment, request.TermMonths, Evaluate(request).StressRate));
        }

        /// <summary>Потолок суммы: максимум продукта, кратность обороту, DSCR не ниже порога и LTV залога.</summary>
        public decimal Cap(LoanRequest request)
        {
            var cap = Math.Min(product.MaxAmount, Math.Min(CreditPolicy.TurnoverCap(product, cashflow.AverageMonthlyTurnover), MaxAmountByDscr(request)));
            if (CreditPolicy.CollateralCap(product, request) is { } byCollateral) cap = Math.Min(cap, byCollateral);
            return CreditPolicy.RoundDown(cap);
        }

        /// <summary>Наибольшая сумма не больше запрошенной, которая проходит и по потолку, и по ожидаемым потерям.</summary>
        public Evaluation? Feasible(LoanRequest request)
        {
            var amount = CreditPolicy.RoundDown(Math.Min(request.Amount, Cap(request)));
            while (amount >= product.MinAmount)
            {
                var evaluation = Evaluate(request with { Amount = amount });
                if (CreditPolicy.WithinManual(product, evaluation.Score.Pd, evaluation.Lgd)) return evaluation;
                var next = CreditPolicy.RoundDown(amount * 0.9m);
                amount = next < amount ? next : amount - 100_000m;
            }
            return null;
        }

        public IReadOnlyList<Alternative> CounterOffers(LoanRequest request, bool umbrellaAvailable)
        {
            var found = new List<Alternative>();

            void Try(LoanRequest variant, Func<decimal, string> title)
            {
                if (Feasible(variant) is not { } e) return;
                var r = e.Context.Request;
                var rate = CreditPolicy.RateFor(product, e.Score.Grade, r);
                found.Add(new Alternative(title(r.Amount), MakeOffer(product, r.Amount, r.TermMonths, rate), r.Umbrella, Math.Round(e.Score.Pd, 4), Math.Round(e.Context.Dscr, 2)));
            }

            Try(request, a => $"{Text.RubShort(a)} на {request.TermMonths} мес.");
            foreach (var term in CreditPolicy.LongerTerms(product, request.TermMonths))
                Try(request with { TermMonths = term }, a => a == request.Amount ? $"Вся сумма на {term} мес." : $"{Text.RubShort(a)} на {term} мес.");
            if (!request.Umbrella && umbrellaAvailable)
                Try(request with { Umbrella = true }, a => $"{Text.RubShort(a)} с поручительством Корпорации МСП");

            // Вариант имеет смысл, только если даёт больше денег, чем основной (на запрошенных условиях)
            var main = found.FirstOrDefault(a => a.Offer.TermMonths == request.TermMonths && a.Umbrella == request.Umbrella);
            return found
                .Where(a => a == main || main is null || a.Offer.Amount > main.Offer.Amount)
                .OrderByDescending(a => a == main)
                .ThenByDescending(a => a.Offer.Amount)
                .Take(MaxAlternatives)
                .ToList();
        }
    }

    private static List<string> AdviceFor(Outcome outcome, Evaluation asked, List<string> stopFactors, LoanRequest request, UmbrellaCheck umbrella, Offer? offer, decimal cap)
    {
        var ctx = asked.Context;
        var advice = new List<string>();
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
            advice.Add($"На запрошенных условиях не проходит, но можем дать {Text.RubShort(offer.Amount)} на {offer.TermMonths} мес. Ниже — другие варианты, которые проходят по политике банка.");
        if (asked.Score.Reasons.Any(r => r.Code is "DSCR_LOW" or "DSCR_THIN"))
            advice.Add("Платёж съедает почти весь свободный поток бизнеса: возьмите меньше, на более долгий срок или снизьте текущие долги.");
        if (CreditPolicy.CollateralCap(ctx.Product, request) is { } byCollateral && request.Amount > byCollateral && byCollateral < cap + 1)
            advice.Add($"Сумма ограничена залогом: банк выдаёт до {CreditPolicy.Config.Collateral.MaxLtv:P0} его оценки. Добавьте залог, чтобы получить больше.");
        if (asked.Score.Reasons.Any(r => r.Code == "MASS_ADDRESS"))
            advice.Add("Подтвердите фактический адрес: договор аренды снимет флаг ФНС.");
        if (asked.Score.Reasons.Any(r => r.Code == "NO_HISTORY"))
            advice.Add("Кредитной истории пока нет: начните с небольшого лимита — после полугода платежей без просрочек условия станут лучше.");
        if (outcome == Outcome.ManualReview)
            advice.Add("Заявку смотрит кредитный аналитик. Обычно это занимает до 1 рабочего дня.");
        if (request.Umbrella && !umbrella.Available)
            advice.Add($"Поручительство Корпорации МСП недоступно: {umbrella.Reason} — посчитали без него.");
        else if (!request.Umbrella && umbrella.Available && outcome is Outcome.CounterOffer or Outcome.ManualReview)
            advice.Add("Проверьте госпрограммы: зонтичное поручительство снижает потери банка — это повышает шанс одобрения и снижает ставку.");
        return advice;
    }
}
