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
}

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
    }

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
}

/// <summary>
/// Кредит после выдачи (J3). Отдельно от заявки: заявка — сделка, кредит — обязательство. Живёт по своей дате
/// <see cref="BusinessDate"/>, а не по часам сервера: имитация времени на демо сдвигает только её.
/// Остатки всегда равны сумме операций — это проверяет <see cref="Reconcile"/>.
/// </summary>
public sealed class Loan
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

    /// <summary>Просроченная сумма по графику, без пеней.</summary>
    public decimal OverdueAmount => CurrentSchedule.Where(i => i.IsOverdue(BusinessDate)).Sum(i => i.Left);

    /// <summary>Сколько нужно внести сегодня: наступившие платежи и пени.</summary>
    public decimal DueNow => CurrentSchedule.Where(i => i.IsDue(BusinessDate)).Sum(i => i.Left) + PenaltyDue;

    /// <summary>Больше этого платить нечего: весь график с процентами и пени за вычетом аванса.</summary>
    public decimal MaxPayment => CurrentSchedule.Sum(i => i.Left) + PenaltyDue - AdvanceBalance;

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
        var plan = revolving
            ? AnnuitySchedule.LimitFee(offer.LimitFeePerMonth, offer.TermMonths, openedOn)
            : AnnuitySchedule.Build(offer.Amount, offer.Rate, offer.TermMonths, openedOn);
        loan._schedule.AddRange(plan.Select(p => new LoanScheduleItem(1, p)));
        // У овердрафта в день подключения денег клиент не получил: долг появится вместе с использованием лимита
        var disbursed = revolving ? 0 : offer.Amount;
        loan.PrincipalOutstanding = disbursed;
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
            if (item.Interest + item.Fee > 0)
            {
                InterestDue += item.Interest;
                FeeDue += item.Fee;
                Log(Operation(LoanOperationKind.Accrual, now, LoanActor.System, item.Interest + item.Fee, interest: item.Interest, fee: item.Fee));
            }
        }
        ApplyAdvance(now);

        var penalty = LendingPolicy.Penalty(OverdueAmount);
        if (penalty > 0)
        {
            PenaltyDue += penalty;
            Log(Operation(LoanOperationKind.Penalty, now, LoanActor.System, penalty, penalty: penalty));
        }
        Refresh();
        return true;
    }

    /// <summary>
    /// Платёж клиента. Очерёдность: просроченные проценты и плата → просроченный долг → текущие → пени; остаток — аванс
    /// до ближайшего платежа. Повтор с тем же ключом возвращает прежнюю операцию, с другой суммой — ошибка.
    /// </summary>
    public LoanOperation Pay(decimal amount, LoanActor actor, DateTimeOffset now, string? idempotencyKey = null)
    {
        if (idempotencyKey is not null && _operations.FirstOrDefault(o => o.IdempotencyKey == idempotencyKey) is { } done)
            return done.Amount == amount ? done : throw new DomainException("Этот ключ уже использован для платежа на другую сумму");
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
        return operation;
    }

    /// <summary>Сверка: остатки равны сумме операций. Пусто — сходится.</summary>
    public IReadOnlyList<string> Reconcile()
    {
        decimal Sum(Func<LoanOperation, decimal> part, params LoanOperationKind[] kinds) => _operations.Where(o => kinds.Contains(o.Kind)).Sum(part);
        var taken = new[] { LoanOperationKind.Payment, LoanOperationKind.AdvanceApplied };
        var problems = new List<string>();
        void Check(string name, decimal balance, decimal expected)
        {
            if (balance != expected) problems.Add($"{name}: остаток {balance}, по операциям {expected}");
        }
        Check("основной долг", PrincipalOutstanding, Sum(o => o.Principal, LoanOperationKind.Disbursement) - Sum(o => o.Principal, taken));
        Check("проценты", InterestDue, Sum(o => o.Interest, LoanOperationKind.Accrual) - Sum(o => o.Interest, taken));
        Check("плата", FeeDue, Sum(o => o.Fee, LoanOperationKind.Accrual) - Sum(o => o.Fee, taken));
        Check("пени", PenaltyDue, Sum(o => o.Penalty, LoanOperationKind.Penalty) - Sum(o => o.Penalty, taken));
        Check("аванс", AdvanceBalance,
            Sum(o => o.Amount - o.Principal - o.Interest - o.Fee - o.Penalty, LoanOperationKind.Payment) - Sum(o => o.Amount, LoanOperationKind.AdvanceApplied));
        return problems;
    }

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
        if (withPenalty) penalty = Math.Min(money, PenaltyDue);

        PrincipalOutstanding -= principal;
        InterestDue -= interest;
        FeeDue -= fee;
        PenaltyDue -= penalty;
        return (principal, interest, fee, penalty);
    }

    /// <summary>Дни просрочки — от самого старого неоплаченного платежа; по ним — статус.</summary>
    private void Refresh()
    {
        var oldest = CurrentSchedule.FirstOrDefault(i => i.IsOverdue(BusinessDate));
        DaysPastDue = oldest is null ? 0 : BusinessDate.DayNumber - oldest.DueOn.DayNumber;

        // Овердрафт закрывается не раньше срока лимита: плата внесена, но лимитом ещё можно пользоваться
        var termOver = !IsRevolving || BusinessDate >= OpenedOn.AddMonths(TermMonths);
        if (termOver && PenaltyDue == 0 && PrincipalOutstanding == 0 && CurrentSchedule.All(i => i.IsPaid))
        {
            MoveTo(LoanStatus.Closed);
            ClosedOn = BusinessDate;
            return;
        }
        // Из дефолта возвращает только погашение: снова «действующим» кредит не становится
        if (Status == LoanStatus.Default) return;
        if (DaysPastDue == 0)
        {
            if (Status == LoanStatus.Overdue) MoveTo(LoanStatus.Active);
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
