using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Domain.Lending;

public enum SignalCode
{
    IncomeDrop,
    ShortForPayment,
    PartialPayment,
    RepeatedDelay,
    CovenantTurnover,
}

public enum SignalLevel
{
    Yellow,
    Red,
}

/// <summary>Ранний сигнал: что будет (Message) и что сделать (Advice). Закрывается сам, когда условие пропало.</summary>
public sealed class LoanSignal
{
    private LoanSignal() => Message = Advice = string.Empty; // для EF Core

    internal LoanSignal(SignalFinding f, DateOnly on, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7(now);
        (Code, Level, Message, Advice, RaisedOn, RaisedAt) = (f.Code, f.Level, f.Message, f.Advice, on, now);
    }

    public Guid Id { get; private set; }
    public SignalCode Code { get; private set; }
    public SignalLevel Level { get; private set; }
    public string Message { get; internal set; }
    public string Advice { get; private set; }

    /// <summary>Дата кредита, когда сигнал появился: видно, что раньше даты платежа.</summary>
    public DateOnly RaisedOn { get; private set; }
    public DateTimeOffset RaisedAt { get; private set; }
    public DateTimeOffset? ResolvedAt { get; internal set; }
    public bool IsOpen => ResolvedAt is null;
}

public sealed record SignalFinding(SignalCode Code, SignalLevel Level, string Message, string Advice);

/// <summary>Что видно по счёту клиента. Null — банк этого не видит (счёт в другом банке): такие сигналы не считаем.</summary>
/// <param name="IncomeRatio">Поступления за 30 дней к ожидаемым.</param>
/// <param name="TurnoverRatio">Обороты сейчас к уровню на выдаче.</param>
/// <param name="BalanceAfterPayment">Прогноз остатка в день ближайшего платежа после его списания.</param>
public sealed record SignalInputs(decimal? IncomeRatio = null, decimal? TurnoverRatio = null, decimal? BalanceAfterPayment = null);

/// <summary>Правила ранних сигналов. Пороги — допущения, <see cref="LendingPolicy"/>.</summary>
public static class LoanSignalRules
{
    public static IReadOnlyList<SignalFinding> Evaluate(Loan loan, SignalInputs data)
    {
        if (loan.Status == LoanStatus.Closed) return [];
        var found = new List<SignalFinding>();
        var next = loan.CurrentSchedule.FirstOrDefault(i => !i.IsDue(loan.BusinessDate) && !i.IsPaid);

        if (data.IncomeRatio is { } income && income < 1 - LendingPolicy.IncomeDropThreshold)
            found.Add(new(SignalCode.IncomeDrop, SignalLevel.Yellow, $"Поступления за 30 дней на {Text.Percent((double)(1 - income))} ниже обычного.",
                "Если спад надолго, попросите новый график заранее: так дешевле, чем просрочка."));

        if (!loan.IsRevolving && next is not null && data.BalanceAfterPayment is < 0
            && next.DueOn.DayNumber - loan.BusinessDate.DayNumber <= LendingPolicy.ShortForPaymentHorizonDays)
            found.Add(new(SignalCode.ShortForPayment, SignalLevel.Red, $"На платёж {next.DueOn:dd.MM.yyyy} может не хватить {Text.RubShort(-data.BalanceAfterPayment.Value)}.",
                "Пополните счёт до этой даты или попросите отсрочку основного долга."));

        if (loan.CurrentSchedule.FirstOrDefault(i => i.IsDue(loan.BusinessDate) && i.Paid > 0 && !i.IsPaid) is { } partial)
            found.Add(new(SignalCode.PartialPayment, SignalLevel.Yellow, $"Платёж {partial.DueOn:dd.MM.yyyy} внесён не полностью: осталось {partial.Left:N2} ₽.",
                "Внесите остаток, чтобы не росли пени."));

        if (Delays(loan) >= 2)
            found.Add(new(SignalCode.RepeatedDelay, SignalLevel.Red, $"За {LendingPolicy.RepeatedDelayMonths} мес. — две задержки платежа или больше.",
                "Перенесите дату или уменьшите платёж новым графиком: повторная просрочка закрывает новые кредиты."));

        if (data.TurnoverRatio is { } turnover && turnover < LendingPolicy.CovenantTurnoverShare)
            found.Add(new(SignalCode.CovenantTurnover, SignalLevel.Yellow, $"Обороты через счёт — {Text.Percent((double)turnover)} от уровня при выдаче.",
                "Если выручка идёт через другой банк, переведите часть оборотов или загрузите выписку."));
        return found;
    }

    /// <summary>Сколько раз за окно начиналась просрочка: пени подряд — одна задержка, но каждый следующий просроченный платёж — ещё одна.</summary>
    private static int Delays(Loan loan)
    {
        var from = loan.BusinessDate.AddMonths(-LendingPolicy.RepeatedDelayMonths);
        var days = loan.Operations.Where(o => o.Kind == LoanOperationKind.Penalty && o.BusinessDate >= from).Select(o => o.BusinessDate).Distinct().Order().ToList();
        var runs = days.Where((d, i) => i == 0 || days[i - 1] != d.AddDays(-1)).Count();
        return Math.Max(runs, loan.CurrentSchedule.Count(i => i.IsOverdue(loan.BusinessDate) && i.DueOn >= from));
    }
}

public sealed partial class Loan
{
    private readonly List<LoanSignal> _signals = [];
    private readonly List<LoanSignal> _raised = [];

    public IReadOnlyList<LoanSignal> Signals => _signals;
    public IEnumerable<LoanSignal> OpenSignals => _signals.Where(s => s.IsOpen).OrderByDescending(s => s.Level).ThenBy(s => s.Code);
    public bool HasRedSignal => _signals.Any(s => s is { IsOpen: true, Level: SignalLevel.Red });

    /// <summary>Новые сигналы этого изменения: по ним в той же транзакции пишутся уведомления.</summary>
    public IReadOnlyList<LoanSignal> TakeRaisedSignals()
    {
        var raised = _raised.ToList();
        _raised.Clear();
        return raised;
    }

    /// <summary>Свести сигналы к найденному: новые открыть, пропавшие закрыть, повтор не дублировать.</summary>
    public bool SyncSignals(IReadOnlyList<SignalFinding> found, DateTimeOffset now)
    {
        var changed = false;
        foreach (var open in _signals.Where(s => s.IsOpen).ToList())
        {
            if (found.FirstOrDefault(f => f.Code == open.Code) is not { } same)
            {
                open.ResolvedAt = now;
                changed = true;
            }
            else if (open.Message != same.Message)
            {
                open.Message = same.Message;
                changed = true;
            }
        }
        foreach (var f in found.Where(f => !_signals.Any(s => s.IsOpen && s.Code == f.Code)))
        {
            var signal = new LoanSignal(f, BusinessDate, now);
            _signals.Add(signal);
            _raised.Add(signal);
            changed = true;
        }
        return changed;
    }
}
