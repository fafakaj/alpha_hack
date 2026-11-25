using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Domain.Lending;

public enum RestructuringStatus
{
    Requested,

    /// <summary>Первая подпись есть, сумма требует второй.</summary>
    AwaitingSecond,
    Approved,
    Declined,
    Cancelled,
}

/// <summary>Запрос клиента на новый график. Решает аналитик, от 50 млн ₽ — двое разных.</summary>
public sealed class Restructuring
{
    private Restructuring() => Reason = RequestedBy = string.Empty; // для EF Core

    internal Restructuring(string reason, int graceMonths, int extendMonths, string requestedBy, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7(now);
        (Reason, GraceMonths, ExtendMonths, RequestedBy, RequestedAt) = (reason, graceMonths, extendMonths, requestedBy, now);
    }

    public Guid Id { get; private set; }
    public string Reason { get; private set; }
    public int GraceMonths { get; private set; }
    public int ExtendMonths { get; private set; }
    public RestructuringStatus Status { get; internal set; }
    public string RequestedBy { get; private set; }
    public DateTimeOffset RequestedAt { get; private set; }
    public string? FirstSignedBy { get; internal set; }
    public string? FirstSignedLogin { get; internal set; }
    public string? DecidedBy { get; internal set; }
    public DateTimeOffset? DecidedAt { get; internal set; }
    public string? Comment { get; internal set; }

    /// <summary>DSCR при новом платеже на момент решения.</summary>
    public double? Dscr { get; internal set; }

    /// <summary>Дата кредита, с которой действует новый график.</summary>
    public DateOnly? AppliedOn { get; internal set; }

    public bool IsOpen => Status is RestructuringStatus.Requested or RestructuringStatus.AwaitingSecond;
}

/// <summary>Каким станет график: для экрана клиента и решения аналитика.</summary>
public sealed record RestructuringPreview(decimal Principal, int PaymentsLeft, decimal OldPayment, decimal GracePayment, decimal NewPayment, DateOnly OldLastPayment, DateOnly NewLastPayment);

// Новый график (J3-R10)
public sealed partial class Loan
{
    private readonly List<Restructuring> _restructurings = [];

    public IReadOnlyList<Restructuring> Restructurings => _restructurings;
    public Restructuring? OpenRestructuring => _restructurings.FirstOrDefault(r => r.IsOpen);
    public bool IsRestructured => !IsRevolving && _restructurings.Any(r => r.Status == RestructuringStatus.Approved);

    /// <summary>На сколько месяцев ещё можно продлить по правилам продукта.</summary>
    public int MaxExtendMonths => IsRevolving ? LendingPolicy.OverdraftExtensionMonths : Math.Max(0, ProductCatalog.Get(Product).MaxTerm - CurrentSchedule.Last().No);

    /// <summary>Почему новый график попросить нельзя; null — можно.</summary>
    public string? RestructuringProblem =>
        Status == LoanStatus.Closed ? "Кредит закрыт"
        : Status == LoanStatus.Default ? "Кредит в дефолте: новый график возможен только через полное погашение"
        : OpenRestructuring is not null ? "Запрос уже на рассмотрении"
        : !IsRevolving && FutureRows().Count == 0 ? "Впереди нет платежей"
        : _tranches.Any(t => t.Status == TrancheStatus.Requested) ? "Сначала дождитесь решения по траншу"
        : null;

    public Restructuring RequestRestructuring(int graceMonths, int extendMonths, string reason, LoanActor actor, DateTimeOffset now)
    {
        if (RestructuringProblem is { } problem) throw new DomainException(problem);
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 300) throw new DomainException("Напишите, почему нужен новый график, — до 300 символов");
        PreviewRestructuring(graceMonths, extendMonths);
        var request = new Restructuring(reason.Trim(), graceMonths, extendMonths, actor.Name, now);
        _restructurings.Add(request);
        return request;
    }

    public void CancelRestructuring(Guid id)
    {
        var request = FindRestructuring(id);
        if (!request.IsOpen) throw new DomainException("Решение уже принято");
        request.Status = RestructuringStatus.Cancelled;
    }

    /// <summary>Как изменится график, если одобрить. Ничего не меняет; те же проверки, что при решении.</summary>
    public RestructuringPreview PreviewRestructuring(int graceMonths, int extendMonths)
    {
        if (IsRevolving)
        {
            if (graceMonths != 0 || extendMonths != LendingPolicy.OverdraftExtensionMonths) throw new DomainException($"Лимит продлевается на {LendingPolicy.OverdraftExtensionMonths} мес.");
            var fee = CurrentSchedule.Last().Fee;
            return new(ApprovedAmount, CurrentSchedule.Count(i => !i.IsPaid) + extendMonths, fee, 0, fee, TermEnd, TermEnd.AddMonths(extendMonths));
        }
        if (graceMonths < 0 || extendMonths < 0 || graceMonths + extendMonths == 0) throw new DomainException("Укажите отсрочку, продление или и то и другое");
        if (graceMonths > LendingPolicy.MaxGraceMonths) throw new DomainException($"Отсрочка основного долга — до {LendingPolicy.MaxGraceMonths} мес.");
        if (extendMonths > MaxExtendMonths) throw new DomainException(MaxExtendMonths == 0 ? "Срок уже максимальный для продукта" : $"Продлить можно на {MaxExtendMonths} мес., не больше");
        var old = FutureRows();
        var tail = RestructuredTail(graceMonths, extendMonths);
        return new(tail.Sum(r => r.Principal), tail.Count, RegularPayment(old), graceMonths > 0 ? tail[Math.Min(graceMonths, tail.Count) - 1].Interest : 0,
            RegularPayment(tail), old[^1].DueOn, tail[^1].DueOn);
    }

    /// <summary>Подпись аналитика. Сумма от порога — нужна вторая, другого сотрудника.</summary>
    public void ApproveRestructuring(Guid id, string analyst, string login, string? comment, double dscr, bool twoSignatures, DateTimeOffset now)
    {
        var request = FindRestructuring(id);
        if (!request.IsOpen) throw new DomainException("Решение уже принято");
        if (dscr < LendingPolicy.MinRestructuringDscr) throw new DomainException($"Новый график не проходит: DSCR {dscr:0.00} ниже {LendingPolicy.MinRestructuringDscr:0.00}. Предложите продление подлиннее");
        if (twoSignatures && request.Status == RestructuringStatus.Requested)
        {
            (request.Status, request.FirstSignedBy, request.FirstSignedLogin, request.Dscr) = (RestructuringStatus.AwaitingSecond, analyst, login, dscr);
            return;
        }
        if (twoSignatures && request.FirstSignedLogin == login) throw new DomainException("Вторую подпись ставит другой сотрудник");
        ApplyRestructuring(request);
        (request.Status, request.DecidedBy, request.DecidedAt, request.Comment, request.Dscr, request.AppliedOn) = (RestructuringStatus.Approved, analyst, now, comment, dscr, BusinessDate);
        if (!IsRevolving && Status != LoanStatus.Restructured) MoveTo(LoanStatus.Restructured);
        Refresh();
    }

    public void DeclineRestructuring(Guid id, string analyst, string? comment, DateTimeOffset now)
    {
        var request = FindRestructuring(id);
        if (!request.IsOpen) throw new DomainException("Решение уже принято");
        if (string.IsNullOrWhiteSpace(comment)) throw new DomainException("Напишите клиенту причину отказа");
        (request.Status, request.DecidedBy, request.DecidedAt, request.Comment) = (RestructuringStatus.Declined, analyst, now, comment.Trim());
    }

    private void ApplyRestructuring(Restructuring request)
    {
        if (IsRevolving)
        {
            var last = CurrentSchedule.Last();
            var rows = Enumerable.Range(1, request.ExtendMonths).Select(k => new PlannedPayment(last.No + k, OpenedOn.AddMonths(last.No + k), 0, 0, last.Fee));
            _schedule.AddRange(rows.Select(r => new LoanScheduleItem(ScheduleVersion, r)));
            TermMonths += request.ExtendMonths;
            return;
        }
        var tail = RestructuredTail(request.GraceMonths, request.ExtendMonths);
        var carry = AccruedToday;
        Reschedule(tail, foldOverdue: true);
        TermMonths += request.ExtendMonths;
        (AccrualFrom, AccruedCarry) = (carry == 0 ? null : BusinessDate, carry);
    }

    /// <summary>Невнесённый долг — в новый график; невнесённые проценты и плата — в ближайший платёж, второй раз они не начисляются.</summary>
    private List<PlannedPayment> RestructuredTail(int grace, int extend)
    {
        var overdue = CurrentSchedule.Where(i => i.IsDue(BusinessDate) && !i.IsPaid).ToList();
        var rows = FutureRows();
        return Tail(FuturePrincipal + overdue.Sum(i => i.Principal - i.PaidPrincipal), rows[0].No, rows[^1].No + extend, BusinessDate, AccruedToday, grace,
            accruedInterest: overdue.Sum(i => i.Interest - i.PaidInterest), accruedFee: overdue.Sum(i => i.Fee - i.PaidFee));
    }

    private List<LoanScheduleItem> FutureRows() => CurrentSchedule.Where(i => !i.IsDue(BusinessDate)).ToList();

    private Restructuring FindRestructuring(Guid id) => _restructurings.FirstOrDefault(r => r.Id == id) ?? throw new DomainException("Такого запроса нет");
}
