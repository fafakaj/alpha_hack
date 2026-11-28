using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Domain.Lending;

/// <summary>Вид операции по кредиту. Операции только добавляются: исправление — новой операцией.</summary>
public enum LoanOperationKind
{
    Disbursement,

    /// <summary>Наступила дата платежа: проценты и плата по графику стали долгом.</summary>
    Accrual,
    Penalty,
    Payment,

    /// <summary>Аванс зачтён в наступивший платёж.</summary>
    AdvanceApplied,

    /// <summary>Досрочное погашение: сверх графика, в день заявления.</summary>
    EarlyRepayment,

    /// <summary>Клиент занял деньги из лимита овердрафта.</summary>
    Draw,

    /// <summary>Исправление ошибочного платежа: новая операция со ссылкой, прежняя не меняется.</summary>
    Reversal,

    /// <summary>Валовая сумма банковского поступления. Зачтённая часть отдельно отражается операцией Payment.</summary>
    AccountIncome,

    /// <summary>Кредит закрыт, а внесённое вперёд осталось: переплату возвращаем клиенту на счёт.</summary>
    Refund,
}

public sealed record AccountIncomeResult(decimal Received, decimal Repaid, decimal Remaining);

/// <summary>Кто сделал операцию: подпись, роль и внутренний ID — как в журнале заявки.</summary>
public sealed record LoanActor(string Name, ActorRole Role, string? Id = null)
{
    public static readonly LoanActor System = new("АБС (симуляция)", ActorRole.System);
}

public sealed class LoanOperation
{
    private LoanOperation() => Actor = string.Empty; // для EF Core

    internal LoanOperation(int no, DateOnly businessDate, DateTimeOffset at, LoanOperationKind kind, LoanActor actor)
    {
        Id = Guid.CreateVersion7(at);
        No = no;
        BusinessDate = businessDate;
        At = at;
        Kind = kind;
        Actor = actor.Name;
        Role = actor.Role;
        ActorId = actor.Id;
    }

    public Guid Id { get; private set; }

    /// <summary>Порядковый номер в кредите. Уникален и в БД: два одновременных изменения не получат один номер.</summary>
    public int No { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public DateTimeOffset At { get; private set; }
    public LoanOperationKind Kind { get; private set; }
    public decimal Amount { get; init; }
    public decimal Principal { get; init; }
    public decimal Interest { get; init; }
    public decimal Penalty { get; init; }
    public decimal Fee { get; init; }
    public string Actor { get; private set; }
    public ActorRole Role { get; private set; }
    public string? ActorId { get; private set; }
    public string? IdempotencyKey { get; init; }

    /// <summary>Какую операцию исправляет сторно.</summary>
    public Guid? ReversalOf { get; init; }

    /// <summary>Причина сторно или номер транша.</summary>
    public string? Note { get; init; }
}

public sealed class LoanScheduleItem
{
    private LoanScheduleItem() { } // для EF Core

    internal LoanScheduleItem(int version, PlannedPayment plan)
    {
        Id = Guid.CreateVersion7();
        ScheduleVersion = version;
        No = plan.No;
        DueOn = plan.DueOn;
        Principal = plan.Principal;
        Interest = plan.Interest;
        Fee = plan.Fee;
        AccruedInterest = plan.AccruedInterest;
        AccruedFee = plan.AccruedFee;
    }

    /// <summary>Прошедший платёж в новой версии графика: внесённое сохраняется.</summary>
    /// <param name="left">false — невнесённая часть ушла в новые платежи, эта строка закрывается внесённой суммой.</param>
    internal LoanScheduleItem Copy(int version, bool left) => new()
    {
        Id = Guid.CreateVersion7(),
        ScheduleVersion = version,
        No = No,
        DueOn = DueOn,
        Principal = left ? Principal : PaidPrincipal,
        Interest = left ? Interest : PaidInterest,
        Fee = left ? Fee : PaidFee,
        PaidPrincipal = PaidPrincipal,
        PaidInterest = PaidInterest,
        PaidFee = PaidFee,
        AccruedInterest = left ? Interest : PaidInterest,
        AccruedFee = left ? Fee : PaidFee,
    };

    public Guid Id { get; private set; }
    public int ScheduleVersion { get; private set; }
    public int No { get; private set; }
    public DateOnly DueOn { get; private set; }
    public decimal Principal { get; private set; }
    public decimal Interest { get; private set; }
    public decimal Fee { get; private set; }
    public decimal PaidPrincipal { get; private set; }
    public decimal PaidInterest { get; private set; }
    public decimal PaidFee { get; private set; }

    /// <summary>Часть процентов и платы, начисленная раньше и перенесённая новым графиком: второй раз не начисляется.</summary>
    public decimal AccruedInterest { get; private set; }
    public decimal AccruedFee { get; private set; }

    public decimal Total => Principal + Interest + Fee;
    public decimal Paid => PaidPrincipal + PaidInterest + PaidFee;
    public decimal Left => Total - Paid;
    public bool IsPaid => Left == 0;

    public bool IsDue(DateOnly on) => DueOn <= on;
    public bool IsOverdue(DateOnly on) => DueOn < on && !IsPaid;

    /// <summary>Гасит проценты и плату; возвращает, сколько ушло на каждую часть.</summary>
    internal (decimal Interest, decimal Fee) PayCharges(decimal money)
    {
        var interest = Math.Min(money, Interest - PaidInterest);
        var fee = Math.Min(money - interest, Fee - PaidFee);
        PaidInterest += interest;
        PaidFee += fee;
        return (interest, fee);
    }

    internal decimal PayPrincipal(decimal money)
    {
        var principal = Math.Min(money, Principal - PaidPrincipal);
        PaidPrincipal += principal;
        return principal;
    }

    /// <summary>Вернуть оплату назад (сторно): сколько удалось снять с этой строки.</summary>
    internal (decimal Principal, decimal Interest, decimal Fee) Unpay(decimal principal, decimal interest, decimal fee)
    {
        var (p, i, f) = (Math.Min(principal, PaidPrincipal), Math.Min(interest, PaidInterest), Math.Min(fee, PaidFee));
        PaidPrincipal -= p;
        PaidInterest -= i;
        PaidFee -= f;
        return (p, i, f);
    }
}

/// <summary>
/// Кредит после выдачи (J3). Отдельно от заявки: заявка — сделка, кредит — обязательство. Живёт по своей дате
/// <see cref="BusinessDate"/>, а не по часам сервера: имитация времени на демо сдвигает только её.
/// Остатки всегда равны сумме операций — это проверяет <see cref="Reconcile"/>.
/// </summary>
public sealed partial class Loan
{
    private readonly List<LoanScheduleItem> _schedule = [];
    private readonly List<LoanOperation> _operations = [];

    private Loan() => CompanyInn = string.Empty; // для EF Core

    public Guid Id { get; private set; }
    public long Number { get; private set; }
    public Guid ApplicationId { get; private set; }
    public string CompanyInn { get; private set; }
    public ProductCode Product { get; private set; }
    public string? AgentId { get; private set; }

    /// <summary>Выданная сумма, у овердрафта — лимит.</summary>
    public decimal ApprovedAmount { get; private set; }
    public decimal Rate { get; private set; }
    public int TermMonths { get; private set; }
    public LoanStatus Status { get; private set; }
    public DateOnly OpenedOn { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public DateOnly? ClosedOn { get; private set; }
    public decimal PrincipalOutstanding { get; private set; }
    public decimal PrincipalDisbursed => _operations
        .Where(o => o.Kind is LoanOperationKind.Disbursement or LoanOperationKind.Draw)
        .Sum(o => o.Principal);
    public decimal InterestDue { get; private set; }
    public decimal FeeDue { get; private set; }
    public decimal PenaltyDue { get; private set; }

    /// <summary>Заплачено вперёд: лежит до ближайшего платежа по графику.</summary>
    public decimal AdvanceBalance { get; private set; }
    public int DaysPastDue { get; private set; }
    public int ScheduleVersion { get; private set; }
    public uint Version { get; private set; }

    public bool IsRevolving => ProductCatalog.Get(Product).IsRevolving;

    /// <summary>Все версии графика; действующая — <see cref="CurrentSchedule"/>.</summary>
    public IReadOnlyList<LoanScheduleItem> Schedule => _schedule;
    public IReadOnlyList<LoanOperation> Operations => _operations;

    public IEnumerable<LoanScheduleItem> CurrentSchedule => _schedule.Where(i => i.ScheduleVersion == ScheduleVersion).OrderBy(i => i.No);

    /// <summary>Ближайший платёж, который ещё не внесён целиком.</summary>
    public LoanScheduleItem? NextPayment => CurrentSchedule.FirstOrDefault(i => !i.IsPaid);

    /// <summary>Просроченная сумма, без пеней: график и просроченный долг по овердрафту.</summary>
    public decimal OverdueAmount => CurrentSchedule.Where(i => i.IsOverdue(BusinessDate)).Sum(i => i.Left) + (OverdraftOverdueSince is null ? 0 : OverdraftDebt);

    /// <summary>Сколько нужно внести сегодня: наступившие платежи, просроченный овердрафт и пени.</summary>
    public decimal DueNow => CurrentSchedule.Where(i => i.IsDue(BusinessDate)).Sum(i => i.Left) + (OverdraftOverdueSince is null ? 0 : OverdraftDebt) + PenaltyDue;

    /// <summary>
    /// Больше этого платить нечего, за вычетом аванса. Кредит — весь график с процентами и пени; тот, что можно закрыть сегодня, —
    /// не больше суммы закрытия: проценты за будущие месяцы клиент не платит. Овердрафт — занятое, наступившая плата за лимит и пени:
    /// будущую плату заранее не берём, иначе после погашения долга форма платежа принимала бы деньги ни за что.
    /// </summary>
    public decimal MaxPayment => Math.Max(0, IsRevolving
        ? CurrentSchedule.Where(i => i.IsDue(BusinessDate)).Sum(i => i.Left) + OverdraftDebt + PenaltyDue - AdvanceBalance
        : Math.Min(CurrentSchedule.Sum(i => i.Left) + PenaltyDue - AdvanceBalance, PayoffToday ?? decimal.MaxValue));

    /// <summary>Кредит по выданной заявке; null — заявка не выдана или без оферты.</summary>
    public static Loan? For(LoanApplication application, DateTimeOffset now)
    {
        if (application is not { Status: ApplicationStatus.Disbursed, Decision.Offer: { } offer }) return null;
        return Open(application.Id, application.CompanyInn, application.Product, application.AgentId, offer, now);
    }

    public static Loan Open(Guid applicationId, string companyInn, ProductCode product, string? agentId, Offer offer, DateTimeOffset now)
    {
        var openedOn = BankDay.Of(now);
        var revolving = ProductCatalog.Get(product).IsRevolving;
        var loan = new Loan
        {
            Id = Guid.CreateVersion7(now),
            ApplicationId = applicationId,
            CompanyInn = companyInn,
            Product = product,
            AgentId = agentId,
            ApprovedAmount = offer.Amount,
            Rate = offer.Rate,
            TermMonths = offer.TermMonths,
            Status = LoanStatus.Active,
            OpenedOn = openedOn,
            BusinessDate = openedOn,
            ScheduleVersion = 1,
        };
        // У овердрафта в день подключения денег клиент не получил: долг появится вместе с использованием лимита.
        // При траншах выдаётся только первый, график — от выданного
        loan.OpenTranches(offer.Tranches);
        var disbursed = revolving ? 0 : loan._tranches.Count > 0 ? loan._tranches[0].Amount : offer.Amount;
        loan.PrincipalOutstanding = disbursed;
        var plan = revolving ? AnnuitySchedule.LimitFee(offer.LimitFeePerMonth, offer.TermMonths, openedOn)
            : loan._tranches.Count > 0 ? loan.Tail(disbursed, 1, offer.TermMonths, openedOn, 0)
            : AnnuitySchedule.Build(offer.Amount, offer.Rate, offer.TermMonths, openedOn);
        loan._schedule.AddRange(plan.Select(p => new LoanScheduleItem(1, p)));
        loan.Log(new LoanOperation(1, openedOn, now, LoanOperationKind.Disbursement, LoanActor.System) { Amount = disbursed, Principal = disbursed });
        return loan;
    }

    /// <summary>
    /// Обработать один день. Идемпотентно: уже прошедший день ничего не меняет (ключ — кредит и дата). Через день перепрыгнуть нельзя —
    /// иначе потерялись бы пени и дата выхода на просрочку.
    /// </summary>
    /// <returns>false — день уже обработан или кредит закрыт.</returns>
    public bool ProcessDay(DateOnly day, DateTimeOffset now)
    {
        if (Status == LoanStatus.Closed || day <= BusinessDate) return false;
        if (day != BusinessDate.AddDays(1)) throw new DomainException($"Кредит обработан по {BusinessDate:dd.MM.yyyy}: пропускать дни нельзя");
        BusinessDate = day;

        foreach (var item in CurrentSchedule.Where(i => i.DueOn == day).ToList())
        {
            var (interest, fee) = (item.Interest - item.AccruedInterest, item.Fee - item.AccruedFee);
            // Новый период процентов: остаток снова по графику
            (AccrualFrom, AccruedCarry) = (null, 0);
            if (interest + fee <= 0) continue;
            InterestDue += interest;
            FeeDue += fee;
            Log(Operation(LoanOperationKind.Accrual, now, LoanActor.System, interest + fee, interest: interest, fee: fee));
        }
        AccrueOverdraft(now);
        ExpireTranches(now);
        ApplyAdvance(now);

        var penalty = LendingPolicy.Penalty(OverdueAmount);
        if (penalty > 0)
        {
            PenaltyDue += penalty;
            Log(Operation(LoanOperationKind.Penalty, now, LoanActor.System, penalty, penalty: penalty));
        }
        Refresh();
        SettleAdvance(LoanActor.System, now);
        return true;
    }

    /// <summary>
    /// Платёж клиента. Очерёдность: просроченные проценты и плата → просроченный долг → текущие → пени; остаток — аванс
    /// до ближайшего платежа. Повтор с тем же ключом возвращает прежнюю операцию, с другой суммой — ошибка.
    /// </summary>
    public LoanOperation Pay(decimal amount, LoanActor actor, DateTimeOffset now, string? idempotencyKey = null)
    {
        if (idempotencyKey is not null && _operations.FirstOrDefault(o => o.IdempotencyKey == idempotencyKey) is { } done)
            return done.Kind == LoanOperationKind.Payment && done.Amount == amount ? done : throw new DomainException("Этот ключ уже использован для платежа на другую сумму");
        if (Status == LoanStatus.Closed) throw new DomainException("Кредит закрыт, платить нечего");
        if (amount <= 0 || amount != LendingPolicy.Round(amount)) throw new DomainException("Сумма платежа — больше нуля и с точностью до копейки");
        if (amount > MaxPayment) throw new DomainException($"Платёж больше всего долга с процентами по графику: можно внести до {MaxPayment:N2} ₽");

        var (principal, interest, fee, penalty) = Allocate(amount, withPenalty: true);
        var rest = amount - principal - interest - fee - penalty;
        AdvanceBalance += rest;
        var operation = new LoanOperation(_operations.Count + 1, BusinessDate, now, LoanOperationKind.Payment, actor)
        {
            Amount = amount,
            Principal = principal,
            Interest = interest,
            Fee = fee,
            Penalty = penalty,
            IdempotencyKey = idempotencyKey,
        };
        Log(operation);
        Refresh();
        SettleAdvance(actor, now);
        return operation;
    }

    public AccountIncomeResult PostAccountIncome(string reference, decimal received, DateOnly bookedOn, LoanActor bank, DateTimeOffset now)
    {
        if (!IsRevolving) throw new DomainException("Автоматическое погашение с поступлений действует для овердрафта");
        if (string.IsNullOrWhiteSpace(reference) || reference.Length > 80 || reference != reference.Trim()) throw new DomainException("Укажите номер банковской проводки до 80 символов");
        if (received <= 0 || received != LendingPolicy.Round(received)) throw new DomainException("Укажите положительную сумму с точностью до копейки");
        var receiptKey = "income:" + reference;
        var repaymentKey = "repay:" + reference;
        if (_operations.FirstOrDefault(o => o.IdempotencyKey == receiptKey) is { } previous)
        {
            if (previous.Amount != received || previous.BusinessDate != bookedOn)
                throw new DomainException("Для этой проводки уже учтены другая сумма или дата");
            var paid = _operations.FirstOrDefault(o => o.IdempotencyKey == repaymentKey)?.Amount ?? 0m;
            return new(received, paid, received - paid);
        }
        if (bookedOn < BusinessDate || bookedOn > BankDay.Of(now) || Status == LoanStatus.Closed)
            throw new DomainException("Проверьте дату проводки и действующий лимит");
        while (BusinessDate < bookedOn && ProcessDay(BusinessDate.AddDays(1), now)) { }
        if (BusinessDate != bookedOn || Status == LoanStatus.Closed) throw new DomainException("Лимит закрыт на дату поступления");
        var repaid = Math.Min(received, Math.Max(0m, Math.Min(MaxPayment, OverdraftDebt + FeeDue + PenaltyDue)));
        Log(new LoanOperation(_operations.Count + 1, bookedOn, now, LoanOperationKind.AccountIncome, bank) { Amount = received, IdempotencyKey = receiptKey });
        if (repaid > 0) Pay(repaid, bank, now, repaymentKey);
        return new(received, repaid, received - repaid);
    }

    /// <summary>Сверка: остатки равны сумме операций. Пусто — сходится.</summary>
    public IReadOnlyList<string> Reconcile()
    {
        decimal Sum(Func<LoanOperation, decimal> part, params LoanOperationKind[] kinds) => _operations.Where(o => kinds.Contains(o.Kind)).Sum(part);
        var taken = new[] { LoanOperationKind.Payment, LoanOperationKind.AdvanceApplied, LoanOperationKind.EarlyRepayment };
        // Сторно возвращает то, что снял платёж
        decimal Taken(Func<LoanOperation, decimal> part) => Sum(part, taken) - Sum(part, LoanOperationKind.Reversal);
        var problems = new List<string>();
        void Check(string name, decimal balance, decimal expected)
        {
            if (balance != expected) problems.Add($"{name}: остаток {balance}, по операциям {expected}");
        }
        Check("основной долг", PrincipalOutstanding, PrincipalDisbursed - Taken(o => o.Principal));
        Check("проценты", InterestDue, Sum(o => o.Interest, LoanOperationKind.Accrual) - Taken(o => o.Interest));
        Check("плата", FeeDue, Sum(o => o.Fee, LoanOperationKind.Accrual) - Taken(o => o.Fee));
        Check("пени", PenaltyDue, Sum(o => o.Penalty, LoanOperationKind.Penalty) - Taken(o => o.Penalty));
        Check("аванс", AdvanceBalance,
            Sum(Rest, LoanOperationKind.Payment) - Sum(Rest, LoanOperationKind.Reversal) - Sum(o => o.Amount, LoanOperationKind.AdvanceApplied, LoanOperationKind.Refund));
        // Обратный порядок: выданного не больше одобренного, график покрывает весь долг
        if (!IsRevolving && Status != LoanStatus.Closed)
            Check("график", PrincipalOutstanding, CurrentSchedule.Sum(i => i.Principal - i.PaidPrincipal));
        return problems;
    }

    private static decimal Rest(LoanOperation o) => o.Amount - o.Principal - o.Interest - o.Fee - o.Penalty;

    /// <summary>Аванс гасит только наступившие платежи: пени клиент платит отдельно и видит их.</summary>
    private void ApplyAdvance(DateTimeOffset now)
    {
        if (AdvanceBalance == 0) return;
        var (principal, interest, fee, _) = Allocate(AdvanceBalance, withPenalty: false);
        var used = principal + interest + fee;
        if (used == 0) return;
        AdvanceBalance -= used;
        Log(Operation(LoanOperationKind.AdvanceApplied, now, LoanActor.System, used, principal, interest, fee));
    }

    private (decimal Principal, decimal Interest, decimal Fee, decimal Penalty) Allocate(decimal money, bool withPenalty)
    {
        decimal principal = 0, interest = 0, fee = 0, penalty = 0;
        var due = CurrentSchedule.Where(i => i.IsDue(BusinessDate) && !i.IsPaid).ToList();
        foreach (var group in new[] { due.Where(i => i.DueOn < BusinessDate).ToList(), due.Where(i => i.DueOn == BusinessDate).ToList() })
        {
            foreach (var item in group)
            {
                var paid = item.PayCharges(money);
                (interest, fee, money) = (interest + paid.Interest, fee + paid.Fee, money - paid.Interest - paid.Fee);
            }
            foreach (var item in group)
            {
                var paid = item.PayPrincipal(money);
                (principal, money) = (principal + paid, money - paid);
            }
        }
        if (IsRevolving)
        {
            // Овердрафт гасится с поступлений: сначала проценты за дни, потом занятое
            var overdraftInterest = Math.Min(money, InterestDue - interest);
            var drawn = Math.Min(money - overdraftInterest, PrincipalOutstanding - principal);
            (interest, principal, money) = (interest + overdraftInterest, principal + drawn, money - overdraftInterest - drawn);
        }
        if (withPenalty) penalty = Math.Min(money, PenaltyDue);

        PrincipalOutstanding -= principal;
        InterestDue -= interest;
        FeeDue -= fee;
        PenaltyDue -= penalty;
        if (IsRevolving && PrincipalOutstanding == 0) DrawnSince = null;
        return (principal, interest, fee, penalty);
    }

    /// <summary>Дни просрочки — от самого старого неоплаченного платежа; по ним — статус.</summary>
    private void Refresh()
    {
        var before = Bucket;
        var since = new[] { CurrentSchedule.FirstOrDefault(i => i.IsOverdue(BusinessDate))?.DueOn, OverdraftOverdueSince }.Where(d => d is not null).Min();
        DaysPastDue = since is { } first ? BusinessDate.DayNumber - first.DayNumber : 0;
        if (Bucket != before) _bucketMoves.Add(new LoanBucketMove(BusinessDate, before, Bucket));

        // Овердрафт закрывается не раньше срока лимита: плата внесена, но лимитом ещё можно пользоваться.
        // Кредит с невыбранными траншами тоже ещё нужен
        var termOver = !IsRevolving || BusinessDate >= TermEnd;
        if (termOver && UndrawnAmount == 0 && PenaltyDue == 0 && PrincipalOutstanding == 0 && (!IsRevolving || InterestDue == 0) && CurrentSchedule.All(i => i.IsPaid))
        {
            MoveTo(LoanStatus.Closed);
            ClosedOn = BusinessDate;
            return;
        }
        // Из дефолта возвращает только погашение: снова «действующим» кредит не становится
        if (Status == LoanStatus.Default) return;
        if (DaysPastDue == 0)
        {
            if (Status == LoanStatus.Overdue) MoveTo(IsRestructured ? LoanStatus.Restructured : LoanStatus.Active);
            return;
        }
        if (Status != LoanStatus.Overdue) MoveTo(LoanStatus.Overdue);
        if (DaysPastDue >= LendingPolicy.DefaultAfterDays) MoveTo(LoanStatus.Default);
    }

    private void MoveTo(LoanStatus to)
    {
        LoanTransitions.Ensure(Status, to);
        Status = to;
    }

    private LoanOperation Operation(LoanOperationKind kind, DateTimeOffset now, LoanActor actor, decimal amount, decimal principal = 0, decimal interest = 0, decimal fee = 0, decimal penalty = 0) =>
        new(_operations.Count + 1, BusinessDate, now, kind, actor) { Amount = amount, Principal = principal, Interest = interest, Fee = fee, Penalty = penalty };

    private void Log(LoanOperation operation) => _operations.Add(operation);
}
