using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Domain.Lending;

/// <summary>Что сделать с графиком после частичного досрочного погашения.</summary>
public enum EarlyRepaymentMode
{
    /// <summary>Платёж прежний, кредит закончится раньше.</summary>
    ShorterTerm,

    /// <summary>Срок прежний, платёж меньше.</summary>
    SmallerPayment,
}

/// <summary>Расчёт досрочного погашения до подтверждения: ничего не меняет.</summary>
/// <param name="Total">Сколько списать со счёта сегодня; проценты за дни с прошлого платежа — внутри.</param>
/// <param name="FromAdvance">Сколько возьмём из внесённого вперёд (только при полном погашении).</param>
/// <param name="Saving">На сколько меньше процентов и платы клиент заплатит до конца срока.</param>
public sealed record EarlyRepaymentQuote(bool Full, EarlyRepaymentMode Mode, decimal Total, decimal Interest, decimal Principal, decimal FromAdvance, decimal Saving,
    decimal OldPayment, decimal NewPayment, DateOnly OldLastPayment, DateOnly NewLastPayment, int PaymentsLeft, decimal Fee = 0)
{
    public DateOnly BusinessDate { get; init; }
}

/// <summary>Переход кредита между корзинами просрочки — для миграции портфеля.</summary>
public sealed class LoanBucketMove
{
    private LoanBucketMove() { } // для EF Core

    internal LoanBucketMove(DateOnly on, DelayBucket from, DelayBucket to)
    {
        Id = Guid.CreateVersion7();
        (On, From, To) = (on, from, to);
    }

    public Guid Id { get; private set; }
    public DateOnly On { get; private set; }
    public DelayBucket From { get; private set; }
    public DelayBucket To { get; private set; }
}

// Обслуживание: досрочное погашение, овердрафт, сторно и пересчёт графика
public sealed partial class Loan
{
    private readonly List<LoanBucketMove> _bucketMoves = [];

    /// <summary>С какого дня проценты текущего периода считаются по дням (досрочное, транш); null — обычный период графика.</summary>
    public DateOnly? AccrualFrom { get; private set; }

    /// <summary>Проценты этого периода, набежавшие до <see cref="AccrualFrom"/>: войдут в ближайший платёж.</summary>
    public decimal AccruedCarry { get; private set; }

    /// <summary>Овердрафт: с какого дня счёт в минусе без перерыва.</summary>
    public DateOnly? DrawnSince { get; private set; }

    /// <summary>Последняя сверка нашла расхождение; null — сходится.</summary>
    public string? Discrepancy { get; private set; }

    public IReadOnlyList<LoanBucketMove> BucketMoves => _bucketMoves;
    public DelayBucket Bucket => DelayBuckets.Of(DaysPastDue);
    public DateOnly TermEnd => OpenedOn.AddMonths(TermMonths);

    /// <summary>Овердрафт: занятое и проценты за дни. У кредита — 0: его долг в графике.</summary>
    public decimal OverdraftDebt => IsRevolving ? PrincipalOutstanding + InterestDue : 0;

    /// <summary>С какого дня овердрафт просрочен: минус дольше предела или лимит закончился, а долг остался.</summary>
    public DateOnly? OverdraftOverdueSince
    {
        get
        {
            if (!IsRevolving || OverdraftDebt == 0) return null;
            var byLength = DrawnSince?.AddDays(LendingPolicy.OverdraftMaxDays);
            var since = byLength is { } day && day < TermEnd ? day : TermEnd;
            return since < BusinessDate ? since : null;
        }
    }

    /// <summary>Сколько ещё можно занять.</summary>
    public decimal AvailableLimit => IsRevolving && Status != LoanStatus.Closed ? ApprovedAmount - PrincipalOutstanding : 0;

    private decimal FuturePrincipal => CurrentSchedule.Where(i => !i.IsDue(BusinessDate)).Sum(i => i.Principal);

    private DateOnly PeriodStart => AccrualFrom ?? CurrentSchedule.LastOrDefault(i => i.IsDue(BusinessDate))?.DueOn ?? OpenedOn;

    /// <summary>Проценты за дни текущего периода: фактические дни / 365.</summary>
    public decimal AccruedToday => IsRevolving ? 0 : AccruedCarry + LendingPolicy.Round(FuturePrincipal * Rate * (BusinessDate.DayNumber - PeriodStart.DayNumber) / 365);

    // ---------- Досрочное погашение ----------

    /// <summary>Полное досрочное погашение до зачёта аванса: будущий основной долг, проценты за дни и перенесённое новым графиком.</summary>
    private decimal FullEarlyAmount => FuturePrincipal + AccruedToday + FutureRows().Sum(i => i.AccruedInterest + i.AccruedFee);

    /// <summary>Сколько внести сегодня, чтобы кредит закрылся этим платежом; null — так закрыть нельзя (овердрафт, невыбранные транши, впереди платежей нет).</summary>
    public decimal? PayoffToday => IsRevolving || Status == LoanStatus.Closed || UndrawnAmount > 0 || FuturePrincipal <= 0 ? null
        : DueNow + Math.Max(0, FullEarlyAmount - AdvanceBalance);

    /// <summary>Наступившее оплачено, а внесённого вперёд хватает на полное досрочное погашение.</summary>
    public bool CoveredByAdvance => PayoffToday is not null && DueNow == 0 && AdvanceBalance >= FullEarlyAmount;

    /// <summary>
    /// Внесённое вперёд пора разнести: его хватает на закрытие кредита; у овердрафта есть и аванс, и занятое;
    /// кредит закрыт, а переплата осталась.
    /// </summary>
    public bool AdvanceToSettle =>
        CoveredByAdvance
        || AdvanceBalance > 0 && (Status == LoanStatus.Closed || IsRevolving && OverdraftDebt > 0);

    /// <summary>
    /// Разнести аванс: весь долг уже внесён — закрыть кредит сейчас, а не держать деньги до конца графика (иначе клиенту
    /// предлагали бы платить и гасить дальше); у овердрафта — сразу погасить занятое; после закрытия — вернуть переплату.
    /// Вызывается после платежа, займа из лимита, дня и при открытии кредита клиентом.
    /// </summary>
    /// <returns>true — что-то изменилось.</returns>
    public bool SettleAdvance(LoanActor actor, DateTimeOffset now)
    {
        if (!AdvanceToSettle) return false;
        if (CoveredByAdvance) RepayEarly(null, EarlyRepaymentMode.ShorterTerm, 0, actor, now);
        else if (Status != LoanStatus.Closed)
        {
            ApplyAdvance(now);
            Refresh();
        }
        RefundIfClosed(now);
        return true;
    }

    private void RefundIfClosed(DateTimeOffset now)
    {
        if (Status != LoanStatus.Closed || AdvanceBalance <= 0) return;
        Log(Operation(LoanOperationKind.Refund, now, LoanActor.System, AdvanceBalance));
        AdvanceBalance = 0;
    }

    /// <summary>Почему досрочно погасить нельзя; null — можно.</summary>
    public string? EarlyRepaymentProblem =>
        Status == LoanStatus.Closed ? "Кредит закрыт"
        : IsRevolving ? "Овердрафт гасится обычным платежом в любой день"
        : DueNow > 0 ? $"Сначала внесите {DueNow:N2} ₽ — наступивший платёж и пени"
        : FuturePrincipal <= 0 ? "Досрочно гасить нечего"
        : null;

    /// <param name="amount">Сколько внести; null — погасить полностью.</param>
    public EarlyRepaymentQuote QuoteEarlyRepayment(decimal? amount, EarlyRepaymentMode mode)
    {
        if (EarlyRepaymentProblem is { } problem) throw new DomainException(problem);
        var interest = AccruedToday;
        var left = FutureRows();
        var charges = left.Sum(i => i.Interest + i.Fee);
        // Проценты и плата, перенесённые новым графиком: они уже в долге, при полном погашении платятся сразу
        var (foldedInterest, foldedFee) = (left.Sum(i => i.AccruedInterest), left.Sum(i => i.AccruedFee));
        var full = FullEarlyAmount;
        var oldPayment = RegularPayment(left);
        if (amount is null || amount >= full)
        {
            if (amount > full) throw new DomainException($"Для полного погашения достаточно {full:N2} ₽");
            if (UndrawnAmount > 0) throw new DomainException("Есть невыбранные транши: сначала откажитесь от них");
            var fromAdvance = Math.Min(AdvanceBalance, full);
            return new(true, mode, full - fromAdvance, interest + foldedInterest, FuturePrincipal, fromAdvance, charges - interest - foldedInterest - foldedFee, oldPayment, 0, left[^1].DueOn, BusinessDate, 0, foldedFee) { BusinessDate = BusinessDate };
        }
        if (amount != LendingPolicy.Round(amount.Value)) throw new DomainException("Сумма — с точностью до копейки");
        if (amount <= interest) throw new DomainException($"Больше {interest:N2} ₽: столько процентов набежало с прошлого платежа, в долг ушло бы ноль");
        var principal = amount.Value - interest;
        var tail = EarlyTail(FuturePrincipal - principal, mode, oldPayment);
        return new(false, mode, amount.Value, interest, principal, 0, charges - interest - tail.Sum(r => r.Interest + r.Fee), oldPayment, RegularPayment(tail), left[^1].DueOn, tail[^1].DueOn, tail.Count) { BusinessDate = BusinessDate };
    }

    /// <summary>Погасить досрочно ровно на показанных условиях; если расчёт с тех пор изменился — ошибка, а не другая сумма.</summary>
    public LoanOperation RepayEarly(decimal? amount, EarlyRepaymentMode mode, decimal expectedTotal, LoanActor actor, DateTimeOffset now, string? idempotencyKey = null, DateOnly? expectedBusinessDate = null)
    {
        if (idempotencyKey is not null && _operations.FirstOrDefault(o => o.IdempotencyKey == idempotencyKey) is { } done)
            return done.Kind == LoanOperationKind.EarlyRepayment && done.Amount == expectedTotal ? done : throw new DomainException("Этот ключ уже использован для другой суммы");
        var quote = QuoteEarlyRepayment(amount, mode);
        if (expectedBusinessDate is { } date && (date != BusinessDate || quote.Total != expectedTotal))
            throw new StaleVersionException($"Расчёт изменился. На {BusinessDate:dd.MM.yyyy} требуется {quote.Total:N2} ₽. Подтвердите новый расчёт.");
        if (quote.Total != expectedTotal) throw new DomainException($"Расчёт изменился: сейчас нужно {quote.Total:N2} ₽. Посмотрите его ещё раз");
        var tail = quote.Full ? [] : EarlyTail(FuturePrincipal - quote.Principal, mode, quote.OldPayment);
        if (AccruedToday is > 0 and var accrued)
        {
            InterestDue += accrued;
            Log(Operation(LoanOperationKind.Accrual, now, LoanActor.System, accrued, interest: accrued));
        }
        Reschedule(tail);
        (AccrualFrom, AccruedCarry) = (BusinessDate, 0);
        // Внесённое вперёд идёт первым: сначала проценты и плата, потом долг
        var (principal, interest, fee) = (quote.Principal, quote.Interest, quote.Fee);
        if (quote.FromAdvance > 0)
        {
            var i = Math.Min(quote.FromAdvance, interest);
            var f = Math.Min(quote.FromAdvance - i, fee);
            var p = quote.FromAdvance - i - f;
            AdvanceBalance -= quote.FromAdvance;
            (principal, interest, fee) = (principal - p, interest - i, fee - f);
            Log(Operation(LoanOperationKind.AdvanceApplied, now, LoanActor.System, quote.FromAdvance, p, i, f));
        }
        PrincipalOutstanding -= quote.Principal;
        InterestDue -= quote.Interest;
        FeeDue -= quote.Fee;
        var operation = new LoanOperation(_operations.Count + 1, BusinessDate, now, LoanOperationKind.EarlyRepayment, actor)
        {
            Amount = quote.Total,
            Principal = principal,
            Interest = interest,
            Fee = fee,
            IdempotencyKey = idempotencyKey,
            Note = quote.Full ? "Полное досрочное погашение" : mode == EarlyRepaymentMode.ShorterTerm ? "Меньше срок" : "Меньше платёж",
        };
        Log(operation);
        Refresh();
        RefundIfClosed(now);
        return operation;
    }

    private List<PlannedPayment> EarlyTail(decimal principal, EarlyRepaymentMode mode, decimal oldPayment)
    {
        var rows = FutureRows();
        var grace = rows.TakeWhile(r => r.Principal == 0).Count();
        return Tail(principal, rows[0].No, rows[^1].No, BusinessDate, 0, grace < rows.Count ? grace : 0, mode == EarlyRepaymentMode.ShorterTerm ? oldPayment : null,
            rows.Sum(r => r.AccruedInterest), rows.Sum(r => r.AccruedFee));
    }

    /// <summary>Обычный платёж графика: предпоследняя строка — у первой неполный период, у последней остаток округления.</summary>
    private static decimal RegularPayment(IReadOnlyList<PlannedPayment> rows) => rows.Count == 0 ? 0 : rows[^Math.Min(2, rows.Count)] is var r ? r.Principal + r.Interest : 0;
    private static decimal RegularPayment(IReadOnlyList<LoanScheduleItem> rows) => rows.Count == 0 ? 0 : rows[^Math.Min(2, rows.Count)] is var r ? r.Principal + r.Interest : 0;

    // ---------- Овердрафт ----------

    /// <summary>Почему занять из лимита нельзя; null — можно.</summary>
    public string? DrawProblem =>
        !IsRevolving ? "Занять можно только из лимита овердрафта"
        : Status == LoanStatus.Closed ? "Лимит закрыт"
        : BusinessDate >= TermEnd ? "Срок лимита закончился: попросите продление"
        : DaysPastDue > 0 ? "Есть просрочка: сначала внесите её"
        : AvailableLimit <= 0 ? "Лимит занят полностью"
        : null;

    public LoanOperation Draw(decimal amount, LoanActor actor, DateTimeOffset now, string? idempotencyKey = null)
    {
        if (idempotencyKey is not null && _operations.FirstOrDefault(o => o.IdempotencyKey == idempotencyKey) is { } done)
            return done.Kind == LoanOperationKind.Draw && done.Amount == amount ? done : throw new DomainException("Этот ключ уже использован для другой суммы");
        if (DrawProblem is { } problem) throw new DomainException(problem);
        if (amount <= 0 || amount != LendingPolicy.Round(amount)) throw new DomainException("Сумма — больше нуля и с точностью до копейки");
        if (amount > AvailableLimit) throw new DomainException($"В лимите осталось {AvailableLimit:N2} ₽");
        if (PrincipalOutstanding == 0) DrawnSince = BusinessDate;
        PrincipalOutstanding += amount;
        var operation = new LoanOperation(_operations.Count + 1, BusinessDate, now, LoanOperationKind.Draw, actor) { Amount = amount, Principal = amount, IdempotencyKey = idempotencyKey };
        Log(operation);
        Refresh();
        // Деньги клиента уже у банка: занятое сразу гасится внесённым вперёд, проценты на него не идут
        SettleAdvance(actor, now);
        return operation;
    }

    public decimal OverdraftInterestPerDay() => IsRevolving ? LendingPolicy.Round(PrincipalOutstanding * Rate / 365) : 0;

    /// <summary>Проценты за день — на занятое к началу дня.</summary>
    private void AccrueOverdraft(DateTimeOffset now)
    {
        var interest = OverdraftInterestPerDay();
        if (interest == 0) return;
        InterestDue += interest;
        Log(Operation(LoanOperationKind.Accrual, now, LoanActor.System, interest, interest: interest));
    }

    // ---------- Сторно ----------

    /// <summary>Почему операцию нельзя сторнировать; null — можно.</summary>
    public string? ReversalProblem(LoanOperation operation) =>
        Status == LoanStatus.Closed ? "Кредит закрыт"
        : operation.Kind != LoanOperationKind.Payment ? "Сторнируется только платёж"
        : _operations.Any(o => o.ReversalOf == operation.Id) ? "Платёж уже сторнирован"
        : _operations.Any(o => o.No > operation.No && o.Kind is LoanOperationKind.EarlyRepayment) || ScheduleChangedAfter(operation) ? "После платежа график уже меняли"
        : Rest(operation) > AdvanceBalance ? "Аванс из этого платежа уже зачтён"
        : null;

    private bool ScheduleChangedAfter(LoanOperation operation) =>
        _restructurings.Any(r => r.AppliedOn is { } on && on >= operation.BusinessDate) || _tranches.Any(t => t.No > 1 && t.DisbursedOn is { } on && on >= operation.BusinessDate);

    /// <summary>Вернуть ошибочный платёж: остатки растут обратно, прежняя операция не меняется.</summary>
    public LoanOperation Reverse(Guid operationId, string reason, LoanActor actor, DateTimeOffset now)
    {
        var operation = _operations.FirstOrDefault(o => o.Id == operationId) ?? throw new DomainException("Операции с таким ID нет");
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 200) throw new DomainException("Напишите причину сторно — до 200 символов");
        if (ReversalProblem(operation) is { } problem) throw new DomainException(problem);
        var (principal, interest, fee) = (operation.Principal, operation.Interest, operation.Fee);
        foreach (var item in CurrentSchedule.Reverse())
        {
            var back = item.Unpay(principal, interest, fee);
            (principal, interest, fee) = (principal - back.Principal, interest - back.Interest, fee - back.Fee);
        }
        // У овердрафта долга в графике нет: остаток вернулся прямо в занятое
        if (IsRevolving && principal > 0 && PrincipalOutstanding == 0) DrawnSince = operation.BusinessDate;
        PrincipalOutstanding += operation.Principal;
        InterestDue += operation.Interest;
        FeeDue += operation.Fee;
        PenaltyDue += operation.Penalty;
        AdvanceBalance -= Rest(operation);
        var reversal = new LoanOperation(_operations.Count + 1, BusinessDate, now, LoanOperationKind.Reversal, actor)
        {
            Amount = operation.Amount,
            Principal = operation.Principal,
            Interest = operation.Interest,
            Fee = operation.Fee,
            Penalty = operation.Penalty,
            ReversalOf = operation.Id,
            Note = reason.Trim(),
        };
        Log(reversal);
        Refresh();
        return reversal;
    }

    /// <summary>Ежедневная сверка: запомнить результат, чтобы расхождение увидели аналитик и метрика.</summary>
    /// <returns>true — результат изменился.</returns>
    public bool RecordReconciliation()
    {
        var found = Reconcile();
        var text = found.Count == 0 ? null : string.Join("; ", found);
        if (text?.Length > 500) text = text[..500];
        if (text == Discrepancy) return false;
        Discrepancy = text;
        return true;
    }

    // ---------- Пересчёт графика ----------

    /// <summary>Новая версия графика: прошедшие строки — с внесённым, дальше — новые. Прежняя версия остаётся.</summary>
    /// <param name="foldOverdue">Невнесённое из прошедших строк перенесено в новые платежи.</param>
    private void Reschedule(IEnumerable<PlannedPayment> future, bool foldOverdue = false)
    {
        var past = CurrentSchedule.Where(i => i.IsDue(BusinessDate)).ToList();
        ScheduleVersion++;
        _schedule.AddRange(past.Select(i => i.Copy(ScheduleVersion, left: !foldOverdue)).Where(i => i.Total > 0));
        _schedule.AddRange(future.Select(p => new LoanScheduleItem(ScheduleVersion, p)));
    }

    /// <summary>Остаток графика с текущими условиями кредита; см. <see cref="AnnuitySchedule.Tail"/>.</summary>
    private List<PlannedPayment> Tail(decimal principal, int firstNo, int lastNo, DateOnly from, decimal carry, int grace = 0, decimal? keepPayment = null,
        decimal accruedInterest = 0, decimal accruedFee = 0)
    {
        var rows = AnnuitySchedule.Tail(principal, Rate, OpenedOn, firstNo, lastNo, from, carry, grace, keepPayment, UndrawnFee);
        if (rows.Count > 0 && accruedInterest + accruedFee > 0)
            rows[0] = rows[0] with { Interest = rows[0].Interest + accruedInterest, Fee = rows[0].Fee + accruedFee, AccruedInterest = accruedInterest, AccruedFee = accruedFee };
        return rows;
    }
}
