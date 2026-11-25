using AlfaVovremya.Domain.Borrowers;

namespace AlfaVovremya.Domain.Cashflow;

public sealed record DayPoint(DateOnly Date, decimal Balance, decimal Income, IReadOnlyList<RecurringPayment> Outflows, bool IsForecast);

/// <summary>
/// Кассовый разрыв: Date — первый день в минусе, Amount — худшая точка на всём горизонте прогноза, WorstDate — её дата.
/// Structural — отток постоянный (к концу горизонта остаток в минусе или в минусе больше 40% дней):
/// овердрафт такой разрыв не закрывает и стал бы постоянным финансированием, поэтому радар его не предлагает.
/// </summary>
public sealed record CashGap(DateOnly Date, int DaysAhead, decimal Amount, IReadOnlyList<RecurringPayment> Causes, decimal SuggestedLimit, bool Structural = false, DateOnly? RecoveryDate = null,
    DateOnly? WorstDate = null);

/// <param name="ObservedTurnover">Обороты только фактических месяцев (выписка другого банка): по ним считается вариация.</param>
public sealed record CashflowForecast(
    IReadOnlyList<DayPoint> History,
    IReadOnlyList<DayPoint> Forecast,
    CashGap? Gap,
    IReadOnlyList<decimal> MonthlyTurnover,
    IReadOnlyList<decimal>? ObservedTurnover = null)
{
    public decimal AverageMonthlyTurnover => MonthlyTurnover.Count == 0 ? 0 : MonthlyTurnover.Average();

    /// <summary>
    /// Коэффициент вариации помесячных поступлений — мера стабильности выручки. По выписке — только по фактическим
    /// месяцам: месяцы вне выписки заполнены оценкой, и их разброс выдуман.
    /// </summary>
    public double TurnoverVariation
    {
        get
        {
            var basis = ObservedTurnover is { Count: > 1 } observed ? observed : MonthlyTurnover;
            if (basis.Count == 0) return 0;
            var avg = (double)basis.Average();
            if (avg == 0) return 0;
            var variance = basis.Average(v => Math.Pow((double)v - avg, 2));
            return Math.Sqrt(variance) / avg;
        }
    }
}

/// <summary>Движение по счёту из-за кредита: плюс — выдача, минус — платёж.</summary>
public sealed record LoanCash(DateOnly On, decimal Amount, string Name);

/// <summary>
/// Кредит нашего банка в прогнозе: что уже прошло по счёту и что предстоит по графику. У овердрафта денег в день подключения нет
/// (они приходят в дни минуса), Limit и Rate — для процентов за эти дни.
/// </summary>
public sealed record LoanFlow(IReadOnlyList<LoanCash> Cash, decimal Limit = 0, decimal Rate = 0)
{
    /// <summary>Проценты за день: только на занятую часть лимита, то есть на минус по счёту в пределах лимита.</summary>
    public decimal InterestPerDay(decimal balance) => Limit <= 0 || balance >= 0 ? 0 : Math.Round(Math.Min(-balance, Limit) * Rate / 365, 2);

    /// <summary>Сколько этот кредит изменил остаток к концу дня date.</summary>
    public decimal BalanceEffect(DateOnly date) => Cash.Where(c => c.On <= date).Sum(c => c.Amount);

    public IEnumerable<RecurringPayment> PaymentsOn(DateOnly date) =>
        Cash.Where(c => c.On == date && c.Amount < 0).Select(c => new RecurringPayment(c.Name, -c.Amount, date.Day));
}

/// <summary>
/// Прогноз остатка: история по выписке + прогноз по сезонности, дню недели и регулярным платежам.
/// Единственный расчёт прогноза: кабинет получает его через GET /api/v1/companies/{inn}/cashflow.
/// </summary>
public sealed class CashflowForecaster
{
    public const int HistoryDays = 60;
    public const int ForecastDays = 60;

    /// <summary>Окно «последних» поступлений для <see cref="AccountProfile.RecentIncomeFactor"/>.</summary>
    public const int RecentDays = 30;
    /// <summary>Доля дней в минусе, начиная с которой отток считается структурным, а не временным разрывом.</summary>
    private const double StructuralNegativeShare = 0.4;

    /// <param name="loans">
    /// Выданные кредиты нашего банка: деньги на счёте и платежи по ним. Последняя точка истории — остаток сейчас,
    /// поэтому кредит, выданный сегодня, в ней уже есть.
    /// </param>
    public CashflowForecast Build(string seedKey, Industry industry, AccountProfile account, DateOnly today, IReadOnlyList<LoanFlow>? loans = null)
    {
        loans ??= [];
        var random = new Mulberry32(SeedOf(seedKey));

        var raw = new List<DayPoint>(HistoryDays);
        decimal running = 0;
        for (var i = HistoryDays; i >= 1; i--)
        {
            var date = today.AddDays(-i);
            var income = ExpectedIncome(industry, account, date) * (1 + (decimal)(random.Next() * 2 - 1) * account.Noise) * (i <= RecentDays ? account.RecentIncomeFactor : 1);
            var outflows = PaymentsOn(account, date);
            running += income - outflows.Sum(p => p.Amount);
            raw.Add(new DayPoint(date, running, income, outflows, false));
        }
        var shift = account.BalanceToday - running;
        var history = raw.Select(p => p with { Balance = p.Balance + shift + loans.Sum(l => l.BalanceEffect(p.Date == today.AddDays(-1) ? today : p.Date)) }).ToList();

        var forecast = new List<DayPoint>(ForecastDays);
        var balance = account.BalanceToday;
        var interest = 0m;
        for (var i = 1; i <= ForecastDays; i++)
        {
            var date = today.AddDays(i);
            // Спад последних 30 дней в прогнозе продолжается: оптимизм скрыл бы будущую нехватку
            var income = ExpectedIncome(industry, account, date) * account.RecentIncomeFactor;
            var outflows = PaymentsOn(account, date);
            balance += income - outflows.Sum(p => p.Amount);
            var credit = loans.SelectMany(l => l.PaymentsOn(date)).ToList();
            // Проценты по овердрафту гасятся поступлениями, поэтому уменьшают остаток всех следующих дней
            var end = balance + loans.Sum(l => l.BalanceEffect(date)) - interest;
            var charged = loans.Sum(l => l.InterestPerDay(end));
            interest += charged;
            forecast.Add(new DayPoint(date, end - charged, income, credit.Count == 0 ? outflows : [.. outflows, .. credit], true));
        }

        var monthly = new List<decimal>(12);
        var observed = new List<decimal>();
        for (var k = 0; k < 12; k++)
        {
            var month = new DateOnly(today.Year, today.Month, 15).AddMonths(k - 12);
            var baseTurnover = account.AvgDailyIncome * 30.4m * account.Seasonality[month.Month - 1];
            var turnover = baseTurnover * (1 + (decimal)(random.Next() * 2 - 1) * account.Noise * 0.5m);
            monthly.Add(turnover);
            if (account.ObservedMonths?.Contains(month.Month) == true) observed.Add(turnover);
        }

        return new CashflowForecast(history, forecast, DetectGap(forecast, today), monthly, account.ObservedMonths is null ? null : observed);
    }

    private static CashGap? DetectGap(List<DayPoint> forecast, DateOnly today)
    {
        var firstNegative = forecast.FirstOrDefault(p => p.Balance < 0);
        if (firstNegative is null) return null;
        // Худшая точка на всём горизонте, а не только у первой просадки: лимит должен закрыть самый глубокий минус
        var trough = forecast.Min(p => p.Balance);
        var troughDate = forecast.First(p => p.Balance == trough).Date;
        var causes = forecast
            .Where(p => p.Date > troughDate.AddDays(-10) && p.Date <= troughDate)
            .SelectMany(p => p.Outflows)
            .ToList();
        var negativeShare = forecast.Count(p => p.Balance < 0) / (double)forecast.Count;
        var structural = forecast[^1].Balance < 0 || negativeShare > StructuralNegativeShare;
        var recovery = forecast.FirstOrDefault(p => p.Date > troughDate && p.Balance >= 0)?.Date;
        var amount = -trough;
        var suggested = Math.Ceiling(amount * 1.2m / 50_000m) * 50_000m;
        return new CashGap(firstNegative.Date, firstNegative.Date.DayNumber - today.DayNumber, amount, causes, suggested, structural, recovery, troughDate);
    }

    private static decimal ExpectedIncome(Industry industry, AccountProfile account, DateOnly date) =>
        account.AvgDailyIncome * account.Seasonality[date.Month - 1] * WeekdayFactor(industry, date);

    private static decimal WeekdayFactor(Industry industry, DateOnly date)
    {
        var weekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        return industry is Industry.Horeca or Industry.Retail
            ? (weekend ? 1.35m : 0.86m)
            : (weekend ? 0.35m : 1.26m);
    }

    private static IReadOnlyList<RecurringPayment> PaymentsOn(AccountProfile account, DateOnly date) =>
        account.Recurring.Where(p => p.DueOn(date)).ToList();

    private static uint SeedOf(string text)
    {
        var h = 2166136261u;
        foreach (var ch in text) h = unchecked((h ^ ch) * 16777619u);
        return h;
    }

    /// <summary>Детерминированный ГПСЧ (порт mulberry32 из JS), чтобы история персонажа не менялась от запуска к запуску.</summary>
    private sealed class Mulberry32(uint seed)
    {
        private uint _state = seed;

        public double Next()
        {
            unchecked
            {
                _state += 0x6D2B79F5u;
                var t = (_state ^ (_state >> 15)) * (1u | _state);
                t = (t + (t ^ (t >> 7)) * (61u | t)) ^ t;
                return (t ^ (t >> 14)) / 4294967296.0;
            }
        }
    }
}
