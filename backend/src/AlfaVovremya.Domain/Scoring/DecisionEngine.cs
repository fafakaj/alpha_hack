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

public sealed class CurrentOverdueRule : IStopRule
{
    public string? Check(ScoringContext ctx) =>
        ctx.Borrower.Bureau.OverdueNow ? "Есть текущая просроченная задолженность" : null;
}

public sealed class TaxDebtRule : IStopRule
{
    public string? Check(ScoringContext ctx) => ctx.Borrower.Flags.TaxDebt ? "Задолженность перед бюджетом" : null;
}

public sealed class MinBusinessAgeRule : IStopRule
{
    public string? Check(ScoringContext ctx) => ctx.BusinessAgeMonths < ctx.Product.MinBusinessAgeMonths
        ? $"Срок бизнеса {ctx.BusinessAgeMonths} мес. — для продукта «{ctx.Product.Name}» нужно от {ctx.Product.MinBusinessAgeMonths}"
        : null;
}

public sealed class CollateralRequiredRule : IStopRule
{
    public string? Check(ScoringContext ctx) =>
        ctx.Product.Collateral == CollateralPolicy.Required && !ctx.Request.Collateral ? "Для продукта обязателен залог" : null;
}

/// <summary>
/// Движок решений: стоп-факторы → балл → лимит → исход по политике продукта → оферта и советы.
/// Скоринг даёт оценку риска, а итог определяет кредитная политика: один и тот же балл
/// может дать разные исходы для разных продуктов (слайд 14 кейса).
/// </summary>
public sealed class DecisionEngine(Scorecard scorecard, IReadOnlyList<IStopRule> stopRules, CashflowForecaster forecaster)
{
    public const string PolicyVersion = "policy-2026.10.1";

    public DecisionEngine() : this(
        Scorecard.Default,
        [new LiquidationRule(), new CurrentOverdueRule(), new TaxDebtRule(), new MinBusinessAgeRule(), new CollateralRequiredRule()],
        new CashflowForecaster())
    {
    }

    public Decision Decide(EnrichmentSnapshot borrower, LoanRequest request, DateOnly today)
    {
        var product = ProductCatalog.Get(request.Product);
        var cashflow = forecaster.Build(borrower.Registration.Inn, borrower.Registration.Industry, borrower.Account, today);
        var ctx = new ScoringContext(
            borrower,
            product,
            request,
            Finance.MonthsBetween(borrower.Registration.RegisteredAt, today),
            cashflow,
            Finance.AnnuityPayment(request.Amount, product.BaseRate, request.TermMonths));

        var stopFactors = stopRules.Select(r => r.Check(ctx)).OfType<string>().ToList();
        var (score, reasons) = scorecard.Evaluate(ctx);
        var riskClass = ToRiskClass(score);
        var rate = RateFor(product, riskClass, request);
        var limit = LimitFor(product, ctx, rate);
        var outcome = ChooseOutcome(product, request, score, limit, stopFactors);
        var offer = outcome == Outcome.Rejected
            ? null
            : MakeOffer(outcome == Outcome.CounterOffer ? limit : request.Amount, request.TermMonths, rate);

        return new Decision(
            outcome,
            score,
            riskClass,
            reasons.OrderByDescending(r => Math.Abs(r.Points)).ToList(),
            stopFactors,
            limit,
            offer,
            AdviceFor(outcome, ctx, stopFactors, reasons, limit),
            PolicyVersion,
            DecisionMaker.Auto);
    }

    public static Offer MakeOffer(decimal amount, int termMonths, decimal rate)
    {
        var payment = Finance.AnnuityPayment(amount, rate, termMonths);
        return new Offer(amount, termMonths, rate, payment, Math.Round(payment * termMonths - amount, 2));
    }

    private static Outcome ChooseOutcome(CreditProduct product, LoanRequest request, int score, decimal limit, List<string> stopFactors)
    {
        if (stopFactors.Count > 0) return Outcome.Rejected;
        var minAuto = product.MinScoreAuto - (request.Umbrella ? 30 : 0);
        if (score < product.MinScoreManual) return Outcome.Rejected;
        if (request.Amount > limit) return limit >= product.MinAmount ? Outcome.CounterOffer : Outcome.Rejected;
        if (request.Amount > product.AutoDecisionLimit || score < minAuto) return Outcome.ManualReview;
        return Outcome.Approved;
    }

    /// <summary>Лимит = минимум из: максимума продукта, кратности обороту, допустимой долговой нагрузки.</summary>
    private static decimal LimitFor(CreditProduct product, ScoringContext ctx, decimal rate)
    {
        var byTurnover = ctx.AvgMonthlyTurnover * product.TurnoverMultiplier * (ctx.Request.Umbrella ? 1.3m : 1m);
        var freePayment = Math.Max(0, ctx.AvgMonthlyTurnover * (decimal)DebtLoadFactor.MaxDebtLoad - ctx.ExistingPayments);
        var byLoad = Finance.PrincipalForPayment(freePayment, rate, ctx.Request.TermMonths);
        var limit = Math.Min(product.MaxAmount, Math.Min(byTurnover, byLoad));
        return Math.Max(0, Math.Floor(limit / 100_000m) * 100_000m);
    }

    private static decimal RateFor(CreditProduct product, RiskClass riskClass, LoanRequest request)
    {
        var premium = riskClass switch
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

    private static RiskClass ToRiskClass(int score) => score switch
    {
        >= 720 => RiskClass.A,
        >= 650 => RiskClass.B,
        >= 580 => RiskClass.C,
        _ => RiskClass.D,
    };

    private static List<string> AdviceFor(Outcome outcome, ScoringContext ctx, List<string> stopFactors, IReadOnlyList<Reason> reasons, decimal limit)
    {
        var advice = new List<string>();
        if (stopFactors.Any(s => s.StartsWith("Срок бизнеса", StringComparison.Ordinal)))
        {
            var wait = ctx.Product.MinBusinessAgeMonths - ctx.BusinessAgeMonths;
            advice.Add($"Вернитесь через {wait} мес. — мы напомним в ленте. Или попробуйте овердрафт: для него хватает 6 месяцев.");
        }
        if (outcome == Outcome.CounterOffer)
        {
            var how = ctx.Request.Umbrella ? "увеличьте срок" : "увеличьте срок или добавьте поручительство Корпорации МСП";
            advice.Add($"Сейчас можем дать {Text.RubShort(limit)}. Чтобы получить больше — {how}.");
        }
        if (reasons.Any(r => r.Code is "DEBT_EXCESSIVE" or "DEBT_HIGH"))
            advice.Add("Снизьте долговую нагрузку: досрочно погасите часть текущих кредитов или лизинга.");
        if (reasons.Any(r => r.Code == "MASS_ADDRESS"))
            advice.Add("Подтвердите фактический адрес: договор аренды снимет флаг ФНС.");
        if (outcome == Outcome.ManualReview)
            advice.Add("Заявку смотрит кредитный аналитик. Обычно это занимает до 1 рабочего дня.");
        if (!ctx.Request.Umbrella && outcome != Outcome.Approved)
            advice.Add("Проверьте госпрограммы: зонтичное поручительство повышает шанс одобрения и снижает ставку.");
        return advice;
    }
}
