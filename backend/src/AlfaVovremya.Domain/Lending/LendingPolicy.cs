using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Domain.Lending;

/// <summary>Правила сопровождения кредита. Всё здесь — ДОПУЩЕНИЯ прототипа (docs/jury-spec.md, J3), не тариф банка.</summary>
public static class LendingPolicy
{
    /// <summary>Пени в день на просроченную сумму, без капитализации: на пени пени не начисляются.</summary>
    public const decimal PenaltyRatePerDay = 0.0005m;

    /// <summary>С какого дня непрерывной просрочки кредит — в дефолте.</summary>
    public const int DefaultAfterDays = 90;

    /// <summary>Овердрафт: сколько дней подряд можно быть в минусе, дальше — просрочка.</summary>
    public const int OverdraftMaxDays = 60;

    /// <summary>Имитация поступлений на демо: какая доля лимита гасится за день, если клиент «платит всё».</summary>
    public const decimal OverdraftDailyRepayment = 0.05m;

    /// <summary>Новый график: отсрочка основного долга — до 6 месяцев; продление овердрафта — на год.</summary>
    public const int MaxGraceMonths = 6, OverdraftExtensionMonths = 12;

    /// <summary>Ниже этого DSCR новый график не одобряем: поток не покрывает даже сам платёж.</summary>
    public const double MinRestructuringDscr = 1.0;

    /// <summary>Ранние сигналы: падение поступлений, окно задержек, обороты к уровню на выдаче, горизонт до платежа.</summary>
    public const decimal IncomeDropThreshold = 0.25m, CovenantTurnoverShare = 0.70m;
    public const int RepeatedDelayMonths = 6, ShortForPaymentHorizonDays = 30;

    /// <summary>Транши: выборка — 12 месяцев, плата за невыбранное — 0,5% годовых, транш — не меньше 10% суммы, не больше четырёх.</summary>
    public const int DrawdownMonths = 12, MaxTranches = 4;
    public const decimal UndrawnFeeRate = 0.005m, MinTrancheShare = 0.10m;

    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static decimal Penalty(decimal overdue) => Round(overdue * PenaltyRatePerDay);
}

/// <summary>День по Москве: дата выдачи и платежей не зависит от часового пояса сервера.</summary>
public static class BankDay
{
    public static DateOnly Of(DateTimeOffset moment) => DateOnly.FromDateTime(moment.ToOffset(TimeSpan.FromHours(3)).DateTime);
}

public enum LoanStatus
{
    Active,
    Overdue,
    Restructured,
    Default,
    Closed,
}

/// <summary>Разрешённые переходы кредита — таблица, как у заявки.</summary>
public static class LoanTransitions
{
    public static readonly IReadOnlyDictionary<LoanStatus, IReadOnlyList<LoanStatus>> Allowed = new Dictionary<LoanStatus, IReadOnlyList<LoanStatus>>
    {
        [LoanStatus.Active] = [LoanStatus.Overdue, LoanStatus.Restructured, LoanStatus.Closed],
        [LoanStatus.Overdue] = [LoanStatus.Active, LoanStatus.Restructured, LoanStatus.Default, LoanStatus.Closed],
        [LoanStatus.Restructured] = [LoanStatus.Overdue, LoanStatus.Closed],
        [LoanStatus.Default] = [LoanStatus.Closed],
        [LoanStatus.Closed] = [],
    };

    public static void Ensure(LoanStatus from, LoanStatus to)
    {
        if (!Allowed[from].Contains(to)) throw new DomainException($"Кредит: переход {from} → {to} не разрешён");
    }
}

/// <summary>Строка графика до записи в кредит.</summary>
/// <param name="AccruedInterest">Часть процентов, уже начисленная раньше (новый график после просрочки).</param>
public sealed record PlannedPayment(int No, DateOnly DueOn, decimal Principal, decimal Interest, decimal Fee, decimal AccruedInterest = 0, decimal AccruedFee = 0)
{
    public decimal Total => Principal + Interest + Fee;
}

/// <summary>
/// Аннуитетный график. Платёж — тот же <see cref="Finance.AnnuityPayment"/>, что в оферте, поэтому совпадает с экраном до копейки;
/// остаток округления — в последнем платеже, сумма основного долга равна выданному.
/// </summary>
public static class AnnuitySchedule
{
    public static IReadOnlyList<PlannedPayment> Build(decimal amount, decimal annualRate, int months, DateOnly openedOn)
    {
        var payment = Finance.AnnuityPayment(amount, annualRate, months);
        var rows = new List<PlannedPayment>(months);
        var left = amount;
        for (var no = 1; no <= months; no++)
        {
            var interest = LendingPolicy.Round(left * annualRate / 12);
            // Последний платёж закрывает остаток; раньше срока остаток не может уйти в минус из-за округления
            var principal = no == months ? left : Math.Clamp(payment - interest, 0, left);
            // Дата — от дня выдачи, а не от прошлого платежа: 31-е после февраля снова становится 31-м
            rows.Add(new PlannedPayment(no, openedOn.AddMonths(no), principal, interest, 0));
            left -= principal;
        }
        return rows;
    }

    /// <summary>
    /// Остаток графика от даты from. Первый период — по дням (факт / 365), если он неполный или в нём уже что-то набежало; остальные — 1/12 года.
    /// </summary>
    /// <param name="carry">Проценты этого периода, набежавшие раньше from.</param>
    /// <param name="grace">Сколько первых платежей — только проценты.</param>
    /// <param name="keepPayment">Оставить такой платёж и закончить раньше.</param>
    /// <param name="fee">Плата в платеже на дату (невыбранные транши).</param>
    public static List<PlannedPayment> Tail(decimal principal, decimal rate, DateOnly openedOn, int firstNo, int lastNo, DateOnly from, decimal carry,
        int grace = 0, decimal? keepPayment = null, Func<DateOnly, decimal>? fee = null)
    {
        var regular = carry == 0 && from == openedOn.AddMonths(firstNo - 1);
        var count = lastNo - firstNo + 1;
        if (grace >= count) throw new DomainException("Отсрочка не может быть на весь оставшийся срок");
        var payment = keepPayment ?? Finance.AnnuityPayment(principal, rate, count - grace);
        var rows = new List<PlannedPayment>(count);
        var left = principal;
        for (var no = firstNo; no <= lastNo && left > 0; no++)
        {
            var due = openedOn.AddMonths(no);
            var interest = no == firstNo && !regular ? carry + LendingPolicy.Round(left * rate * (due.DayNumber - from.DayNumber) / 365) : LendingPolicy.Round(left * rate / 12);
            var part = no == lastNo ? left : no < firstNo + grace ? 0 : Math.Clamp(payment - interest, 0, left);
            rows.Add(new PlannedPayment(no, due, part, interest, fee?.Invoke(due) ?? 0));
            left -= part;
        }
        return rows;
    }

    /// <summary>Овердрафт: ежемесячная плата за лимит. Проценты зависят от использования и начисляются по дням — отдельно.</summary>
    public static IReadOnlyList<PlannedPayment> LimitFee(decimal feePerMonth, int months, DateOnly openedOn) =>
        [.. Enumerable.Range(1, months).Select(no => new PlannedPayment(no, openedOn.AddMonths(no), 0, 0, feePerMonth))];
}
