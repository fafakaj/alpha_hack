using System.Globalization;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Domain.Scoring;

/// <summary>Всё, что нужно факторам и правилам для оценки одной заявки.</summary>
public sealed record ScoringContext(
    EnrichmentSnapshot Borrower,
    CreditProduct Product,
    LoanRequest Request,
    int BusinessAgeMonths,
    CashflowForecast Cashflow,
    decimal NewPayment)
{
    public decimal AvgMonthlyTurnover => Cashflow.AverageMonthlyTurnover;
    public decimal ExistingPayments => Borrower.Bureau.MonthlyPayments;
}

/// <summary>Один признак скоринговой карты. Новый признак — новый класс, движок не меняется.</summary>
public interface IScoringFactor
{
    Reason Evaluate(ScoringContext ctx);
}

internal static class Text
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static string Percent(double share) => (share * 100).ToString("0.#", Ru) + "%";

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

public sealed class BusinessAgeFactor : IScoringFactor
{
    public Reason Evaluate(ScoringContext ctx) => ctx.BusinessAgeMonths switch
    {
        >= 36 => new("AGE_MATURE", $"Бизнесу {Text.Years(ctx.BusinessAgeMonths)} — устойчивый срок", 45),
        >= 12 => new("AGE_OK", $"Бизнесу {Text.Years(ctx.BusinessAgeMonths)}", 15),
        var m => new("AGE_YOUNG", $"Бизнесу всего {m} мес. — мало истории", -60),
    };
}

public sealed class PaymentDisciplineFactor : IScoringFactor
{
    public Reason Evaluate(ScoringContext ctx)
    {
        var bureau = ctx.Borrower.Bureau;
        if (bureau.Overdue30Last12m > 0)
            return new("OVERDUE_HISTORY", $"Просрочки 30+ дней за год: {bureau.Overdue30Last12m}", -45 * bureau.Overdue30Last12m);
        return bureau.Loans.Count > 0
            ? new("GOOD_HISTORY", "Кредиты гасились без просрочек", 40)
            : new("NO_HISTORY", "Кредитной истории пока нет", -10);
    }
}

public sealed class DebtLoadFactor : IScoringFactor
{
    public const double MaxDebtLoad = 0.3;

    public Reason Evaluate(ScoringContext ctx)
    {
        var load = ctx.AvgMonthlyTurnover == 0 ? 1 : (double)((ctx.ExistingPayments + ctx.NewPayment) / ctx.AvgMonthlyTurnover);
        var text = $"Платежи по кредитам — {Text.Percent(load)} от оборота";
        return load switch
        {
            <= 0.1 => new("DEBT_LOW", text, 40),
            <= 0.2 => new("DEBT_MODERATE", text, 10),
            <= MaxDebtLoad => new("DEBT_HIGH", text, -30),
            _ => new("DEBT_EXCESSIVE", $"{text} — выше допустимых {Text.Percent(MaxDebtLoad)}", -70),
        };
    }
}

public sealed class TurnoverStabilityFactor : IScoringFactor
{
    public Reason Evaluate(ScoringContext ctx) => ctx.Cashflow.TurnoverVariation switch
    {
        <= 0.15 => new("TURNOVER_STABLE", "Стабильные поступления на счёт", 35),
        <= 0.3 => new("TURNOVER_SEASONAL", "Выручка заметно колеблется по сезонам", 0),
        _ => new("TURNOVER_VOLATILE", "Сильные колебания выручки", -35),
    };
}

public sealed class RevenueGrowthFactor : IScoringFactor
{
    public Reason Evaluate(ScoringContext ctx)
    {
        var s = ctx.Borrower.Statements;
        if (s.RevenuePrevYear <= 0) return new("REVENUE_UNKNOWN", "Нет годовой отчётности для сравнения", -15);
        var growth = (double)(s.RevenueLastYear / s.RevenuePrevYear) - 1;
        return growth switch
        {
            >= 0.1 => new("REVENUE_GROWTH", $"Выручка выросла на {Text.Percent(growth)} за год", 30),
            >= -0.05 => new("REVENUE_FLAT", "Выручка на уровне прошлого года", 5),
            _ => new("REVENUE_DROP", $"Выручка снизилась на {Text.Percent(-growth)}", -40),
        };
    }
}

public sealed class CreditHungerFactor : IScoringFactor
{
    public Reason Evaluate(ScoringContext ctx)
    {
        var n = ctx.Borrower.Bureau.Inquiries30d;
        return n >= 4
            ? new("MANY_INQUIRIES", $"{n} запроса кредитной истории за месяц — признак «кредитного голода»", -30)
            : new("FEW_INQUIRIES", "Нет всплеска обращений в другие банки", 5);
    }
}

public sealed class RegistryFlagsFactor : IScoringFactor
{
    public Reason Evaluate(ScoringContext ctx) => ctx.Borrower.Flags.MassAddress
        ? new("MASS_ADDRESS", "ФНС: адрес массовой регистрации", -40)
        : new("REGISTRY_CLEAN", "ФНС: нет признаков недостоверности", 10);
}

public sealed class SupportFactor : IScoringFactor
{
    public Reason Evaluate(ScoringContext ctx) => ctx.Request switch
    {
        { Umbrella: true } => new("UMBRELLA", "Поручительство Корпорации МСП покрывает 50% риска", 45),
        { Collateral: true } => new("COLLATERAL", "Есть залог", 35),
        _ => new("NO_SUPPORT", "Без залога и поручительства", 0),
    };
}

/// <summary>Скоринговая карта: базовый балл + сумма вкладов факторов (Composite).</summary>
public sealed class Scorecard(IReadOnlyList<IScoringFactor> factors)
{
    public const int BaseScore = 600;

    public static Scorecard Default { get; } = new(
    [
        new BusinessAgeFactor(),
        new PaymentDisciplineFactor(),
        new DebtLoadFactor(),
        new TurnoverStabilityFactor(),
        new RevenueGrowthFactor(),
        new CreditHungerFactor(),
        new RegistryFlagsFactor(),
        new SupportFactor(),
    ]);

    public (int Score, IReadOnlyList<Reason> Reasons) Evaluate(ScoringContext ctx)
    {
        var reasons = factors.Select(f => f.Evaluate(ctx)).ToList();
        var score = Math.Clamp(BaseScore + reasons.Sum(r => r.Points), 300, 850);
        return (score, reasons);
    }
}
