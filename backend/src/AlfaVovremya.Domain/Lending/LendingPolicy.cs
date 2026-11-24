using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Domain.Lending;

/// <summary>Правила сопровождения кредита. Всё здесь — ДОПУЩЕНИЯ прототипа (docs/jury-spec.md, J3), не тариф банка.</summary>
public static class LendingPolicy
{
    /// <summary>Пени в день на просроченную сумму, без капитализации: на пени пени не начисляются.</summary>
    public const decimal PenaltyRatePerDay = 0.0005m;

    /// <summary>С какого дня непрерывной просрочки кредит — в дефолте.</summary>
    public const int DefaultAfterDays = 90;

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
public sealed record PlannedPayment(int No, DateOnly DueOn, decimal Principal, decimal Interest, decimal Fee)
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

    /// <summary>Овердрафт: ежемесячная плата за лимит. Проценты зависят от использования и начисляются по дням — отдельно.</summary>
    public static IReadOnlyList<PlannedPayment> LimitFee(decimal feePerMonth, int months, DateOnly openedOn) =>
        [.. Enumerable.Range(1, months).Select(no => new PlannedPayment(no, openedOn.AddMonths(no), 0, 0, feePerMonth))];
}
