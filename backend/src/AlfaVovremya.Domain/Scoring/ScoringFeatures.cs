using System.Globalization;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Domain.Scoring;

/// <summary>Всё, что нужно признакам и правилам для оценки одной заявки.</summary>
public sealed record ScoringContext(
    EnrichmentSnapshot Borrower,
    CreditProduct Product,
    LoanRequest Request,
    int BusinessAgeMonths,
    CashflowForecast Cashflow,
    decimal NewPayment,
    decimal Cfads,
    IReadOnlyList<BankExposure>? OwnExposures = null)
{
    public const double MaxDscr = 20;

    public decimal AvgMonthlyTurnover => Cashflow.AverageMonthlyTurnover;

    public IReadOnlyList<BankExposure> Exposures => OwnExposures ?? [];

    /// <summary>
    /// Платежи по всем долгам: из бюро (плавающие ставки — со стрессом, как новый кредит) плюс уже одобренные
    /// и выданные продукты нашего банка (в БКИ их ещё нет).
    /// </summary>
    public decimal ExistingPayments => CreditPolicy.StressedPayments(Borrower.Bureau) + Exposures.Sum(e => e.MonthlyPayment);

    /// <summary>DSCR: во сколько раз поток на обслуживание долга покрывает все платежи по кредитам, включая новый.</summary>
    public double Dscr => DebtCapacity.Dscr(Cfads, ExistingPayments + NewPayment);
}

/// <summary>
/// Признак скоркарты: как получить значение из заявки и как объяснить его клиенту.
/// Баллы за значение даёт обученная модель (scorecard.json). Новый признак — новый класс и переобучение.
/// </summary>
public interface IScoringFeature
{
    string Name { get; }
    double? Value(ScoringContext ctx);
    Reason Explain(ScoringContext ctx, int points);
}

internal static class Text
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static string Percent(double share) => (share * 100).ToString("0.#", Ru) + "%";

    public static string Ratio(double value) => value.ToString("0.0#", Ru);

    public static string Years(int months)
    {
        var y = months / 12;
        if (y == 0) return $"{months} мес.";
        var word = y == 1 ? "год" : y < 5 ? "года" : "лет";
        return $"{y} {word}";
    }

    public static string RubShort(decimal value)
    {
        var abs = Math.Abs(value);
        if (abs >= 1_000_000) return (abs / 1_000_000).ToString(abs >= 10_000_000 ? "0.#" : "0.##", Ru) + " млн ₽";
        if (abs >= 1_000) return Math.Round(abs / 1_000).ToString(Ru) + " тыс. ₽";
        return Math.Round(abs).ToString(Ru) + " ₽";
    }
}

public sealed class BusinessAgeFeature : IScoringFeature
{
    public string Name => "business_age_months";

    public double? Value(ScoringContext ctx) => ctx.BusinessAgeMonths;

    public Reason Explain(ScoringContext ctx, int points) => ctx.BusinessAgeMonths switch
    {
        < 12 and var m => new("AGE_YOUNG", $"Бизнесу всего {m} мес. — мало истории", points),
        _ when points < 0 => new("AGE_SHORT", $"Бизнесу {Text.Years(ctx.BusinessAgeMonths)} — история ещё короткая", points),
        >= 120 => new("AGE_MATURE", $"Бизнесу {Text.Years(ctx.BusinessAgeMonths)} — устойчивый срок", points),
        _ => new("AGE_OK", $"Бизнесу {Text.Years(ctx.BusinessAgeMonths)}", points),
    };
}

public sealed class OverdueFeature : IScoringFeature
{
    public string Name => "overdue_30_12m";

    /// <summary>Нет кредитной истории — нет данных, а не «0 просрочек»: у модели для этого отдельный бин.</summary>
    public double? Value(ScoringContext ctx) => ctx.Borrower.Bureau.HasHistory ? ctx.Borrower.Bureau.Overdue30Last12m : null;

    public Reason Explain(ScoringContext ctx, int points)
    {
        var bureau = ctx.Borrower.Bureau;
        if (!bureau.HasHistory) return new("NO_HISTORY", "Кредитной истории нет — платёжную дисциплину пока не видно", points);
        if (bureau.Overdue30Last12m > 0) return new("OVERDUE_HISTORY", $"Просрочки 30+ дней за год: {bureau.Overdue30Last12m}", points);
        return new("GOOD_HISTORY", "Кредиты гасились без просрочек", points);
    }
}

public sealed class DscrFeature : IScoringFeature
{
    public string Name => "dscr";

    public double? Value(ScoringContext ctx) => ctx.Dscr;

    public Reason Explain(ScoringContext ctx, int points)
    {
        var dscr = ctx.Dscr;
        var text = $"Поток бизнеса покрывает платежи по кредитам в {Text.Ratio(dscr)} раза";
        return dscr switch
        {
            < 1 => new("DSCR_LOW", $"{text} — денег на платежи не хватает", points),
            < (double)CreditPolicy.MinDscr => new("DSCR_THIN", $"{text} — впритык", points),
            _ => new("DSCR_OK", text, points),
        };
    }
}

public sealed class TurnoverVariationFeature : IScoringFeature
{
    public string Name => "turnover_cv";

    public double? Value(ScoringContext ctx) => ctx.Cashflow.TurnoverVariation;

    public Reason Explain(ScoringContext ctx, int points) => ctx.Cashflow.TurnoverVariation switch
    {
        < 0.15 => new("TURNOVER_STABLE", "Стабильные поступления на счёт", points),
        < 0.25 => new("TURNOVER_SEASONAL", "Выручка заметно колеблется по сезонам", points),
        _ => new("TURNOVER_VOLATILE", "Сильные колебания выручки", points),
    };
}

public sealed class RevenueGrowthFeature : IScoringFeature
{
    public string Name => "revenue_growth";

    public double? Value(ScoringContext ctx)
    {
        var s = ctx.Borrower.Statements;
        return s.RevenuePrevYear <= 0 ? null : (double)(s.RevenueLastYear / s.RevenuePrevYear) - 1;
    }

    public Reason Explain(ScoringContext ctx, int points)
    {
        if (Value(ctx) is not { } growth) return new("REVENUE_UNKNOWN", "Нет годовой отчётности для сравнения", points);
        return growth switch
        {
            >= 0.1 => new("REVENUE_GROWTH", $"Выручка выросла на {Text.Percent(growth)} за год", points),
            >= -0.05 => new("REVENUE_FLAT", "Выручка на уровне прошлого года", points),
            _ => new("REVENUE_DROP", $"Выручка снизилась на {Text.Percent(-growth)}", points),
        };
    }
}

public sealed class InquiriesFeature : IScoringFeature
{
    public string Name => "inquiries_30d";

    public double? Value(ScoringContext ctx) => ctx.Borrower.Bureau.Inquiries30d;

    public Reason Explain(ScoringContext ctx, int points)
    {
        var n = ctx.Borrower.Bureau.Inquiries30d;
        if (n >= 3) return new("MANY_INQUIRIES", $"{n} запроса кредитной истории за месяц — признак «кредитного голода»", points);
        return points >= 0
            ? new("FEW_INQUIRIES", "Нет всплеска обращений в другие банки", points)
            : new("SOME_INQUIRIES", $"Запросов кредитной истории за месяц: {n}", points);
    }
}

public sealed class MassAddressFeature : IScoringFeature
{
    public string Name => "mass_address";

    public double? Value(ScoringContext ctx) => ctx.Borrower.Flags.MassAddress ? 1 : 0;

    public Reason Explain(ScoringContext ctx, int points) => ctx.Borrower.Flags.MassAddress
        ? new("MASS_ADDRESS", "ФНС: адрес массовой регистрации", points)
        : new("REGISTRY_CLEAN", "ФНС: нет признаков недостоверности", points);
}

public sealed record ScoreResult(int Score, double Pd, RiskClass Grade, IReadOnlyList<Reason> Reasons);

/// <summary>Скоркарта: базовые баллы + баллы по признакам (Composite) → балл, PD и грейд.</summary>
public sealed class Scorecard
{
    private readonly IReadOnlyList<(IScoringFeature Feature, FeatureBins Bins)> _features;

    public Scorecard(ScorecardModel model, IReadOnlyList<IScoringFeature> features)
    {
        Model = model;
        _features = features.Select(f => (f, model.Feature(f.Name))).ToList();
        var missing = model.Features.Select(f => f.Name).Except(features.Select(f => f.Name)).ToList();
        if (missing.Count > 0) throw new DomainException($"Для признаков модели нет реализации: {string.Join(", ", missing)}");
    }

    public static Scorecard Default { get; } = new(ScorecardModel.Embedded,
    [
        new BusinessAgeFeature(),
        new OverdueFeature(),
        new DscrFeature(),
        new TurnoverVariationFeature(),
        new RevenueGrowthFeature(),
        new InquiriesFeature(),
        new MassAddressFeature(),
    ]);

    public ScorecardModel Model { get; }

    public ScoreResult Evaluate(ScoringContext ctx)
    {
        var reasons = _features.Select(f => f.Feature.Explain(ctx, f.Bins.PointsFor(f.Feature.Value(ctx)).Points)).ToList();
        var score = Model.Scale.BasePoints + reasons.Sum(r => r.Points);
        var pd = Model.PdFromScore(score);
        return new ScoreResult(score, pd, Model.GradeFor(pd), reasons);
    }
}
