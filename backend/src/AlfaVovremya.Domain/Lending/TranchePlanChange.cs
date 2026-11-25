using System.Security.Cryptography;
using System.Text;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Domain.Lending;

public enum PlanChangeStatus
{
    /// <summary>Клиент попросил, решает аналитик.</summary>
    Requested,

    /// <summary>Аналитик согласен: план вступит в силу, когда клиент подпишет его заново.</summary>
    AwaitingSignature,
    Signed,
    Declined,
    Cancelled,
}

/// <summary>Невыданный транш в новом плане: номер прежний, остальное можно изменить.</summary>
public sealed record PlanChangeLine(int No, decimal Amount, DateOnly PlannedOn, string Purpose, string Document = "");

/// <summary>Изменение плана траншей после подписания договора (J2-R12): запрос клиента → решение аналитика → новая подпись клиента.</summary>
public sealed class TranchePlanChange
{
    private TranchePlanChange() => (Reason, RequestedBy, Fingerprint, Lines) = (string.Empty, string.Empty, string.Empty, []); // для EF Core

    internal TranchePlanChange(string reason, IReadOnlyList<PlanChangeLine> lines, string requestedBy, DateTimeOffset now)
    {
        Id = Guid.CreateVersion7(now);
        (Reason, Lines, RequestedBy, RequestedAt, Fingerprint) = (reason, lines, requestedBy, now, FingerprintOf(lines));
    }

    public Guid Id { get; private set; }
    public string Reason { get; private set; }
    public IReadOnlyList<PlanChangeLine> Lines { get; private set; }

    /// <summary>Отпечаток плана: клиент подписывает ровно то, что одобрил аналитик.</summary>
    public string Fingerprint { get; private set; }
    public PlanChangeStatus Status { get; internal set; }
    public string RequestedBy { get; private set; }
    public DateTimeOffset RequestedAt { get; private set; }
    public string? DecidedBy { get; internal set; }
    public DateTimeOffset? DecidedAt { get; internal set; }
    public string? Comment { get; internal set; }
    public string? SignedBy { get; internal set; }
    public DateTimeOffset? SignedAt { get; internal set; }

    public bool IsOpen => Status is PlanChangeStatus.Requested or PlanChangeStatus.AwaitingSignature;

    private static string FingerprintOf(IEnumerable<PlanChangeLine> lines) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join('|', lines.Select(l => FormattableString.Invariant($"{l.No};{l.Amount:0.00};{l.PlannedOn:yyyy-MM-dd};{l.Purpose};{l.Document}"))))));
}

public sealed partial class Loan
{
    private readonly List<TranchePlanChange> _planChanges = [];

    private readonly List<TranchePlanChange> _decidedPlanChanges = [];

    public IReadOnlyList<TranchePlanChange> PlanChanges => _planChanges;

    /// <summary>Решённые в этом изменении: в той же транзакции клиенту уходит уведомление.</summary>
    public IReadOnlyList<TranchePlanChange> TakeDecidedPlanChanges()
    {
        var decided = _decidedPlanChanges.ToList();
        _decidedPlanChanges.Clear();
        return decided;
    }

    public TranchePlanChange? OpenPlanChange => _planChanges.FirstOrDefault(c => c.IsOpen);

    /// <summary>Почему план сейчас не изменить; null — можно.</summary>
    public string? PlanChangeProblem =>
        Status is LoanStatus.Closed or LoanStatus.Default ? "Кредит закрыт или в дефолте"
        : OpenPlanChange is not null ? "Прошлый запрос ещё не решён"
        : _tranches.Any(t => t.Status is TrancheStatus.Requested or TrancheStatus.Approved) ? "Сначала дождитесь решения по траншу"
        : !_tranches.Any(t => t.Status is TrancheStatus.Planned or TrancheStatus.NeedInfo) ? "Невыданных траншей нет"
        : null;

    public TranchePlanChange RequestPlanChange(IReadOnlyList<PlanChangeLine> lines, string reason, LoanActor actor, DateTimeOffset now)
    {
        if (PlanChangeProblem is { } problem) throw new DomainException(problem);
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 300) throw new DomainException("Напишите, почему нужен другой план, — до 300 символов");
        var checkedLines = ValidatedChange(lines);
        if (checkedLines.All(l => FindTranche(l.No) is var t && (t.Amount, t.PlannedOn, t.Purpose, t.Document) == (l.Amount, l.PlannedOn, l.Purpose, l.Document)))
            throw new DomainException("План не изменился");
        var change = new TranchePlanChange(reason.Trim(), checkedLines, actor.Name, now);
        _planChanges.Add(change);
        return change;
    }

    public void CancelPlanChange(Guid id)
    {
        var change = FindPlanChange(id);
        if (!change.IsOpen) throw new DomainException("Решение уже принято");
        change.Status = PlanChangeStatus.Cancelled;
    }

    /// <summary>Согласие аналитика само план не меняет: нужна новая подпись клиента.</summary>
    public void DecidePlanChange(Guid id, bool approve, string analyst, string? comment, DateTimeOffset now)
    {
        var change = FindPlanChange(id);
        if (change.Status != PlanChangeStatus.Requested) throw new DomainException("Запрос уже решён");
        if (!approve && string.IsNullOrWhiteSpace(comment)) throw new DomainException("Напишите клиенту причину отказа");
        if (approve) ValidatedChange(change.Lines);
        (change.Status, change.DecidedBy, change.DecidedAt, change.Comment) = (approve ? PlanChangeStatus.AwaitingSignature : PlanChangeStatus.Declined, analyst, now, comment?.Trim());
        _decidedPlanChanges.Add(change);
    }

    /// <summary>Клиент подписывает новый план. Отпечаток — того плана, который он видел: другой не применится.</summary>
    public void SignPlanChange(Guid id, string fingerprint, LoanActor actor, DateTimeOffset now)
    {
        var change = FindPlanChange(id);
        if (change.Status != PlanChangeStatus.AwaitingSignature) throw new DomainException("План не ждёт подписи");
        if (change.Fingerprint != fingerprint) throw new DomainException("План изменился — откройте его ещё раз перед подписью");
        // За время до подписи кредит мог уйти вперёд: даты и состав проверяем заново
        foreach (var line in ValidatedChange(change.Lines)) FindTranche(line.No).Replan(line);
        (change.Status, change.SignedBy, change.SignedAt) = (PlanChangeStatus.Signed, actor.Name, now);
    }

    /// <summary>Меняются только невыданные транши, сумма договора — прежняя: увеличить кредит планом нельзя.</summary>
    private List<PlanChangeLine> ValidatedChange(IReadOnlyList<PlanChangeLine> lines)
    {
        var open = _tranches.Where(t => t.IsOpen).OrderBy(t => t.No).ToList();
        var ordered = lines.OrderBy(l => l.No).Select(l => l with { Purpose = l.Purpose?.Trim() ?? "", Document = l.Document?.Trim() ?? "" }).ToList();
        if (!ordered.Select(l => l.No).SequenceEqual(open.Select(t => t.No))) throw new DomainException("Менять можно только невыданные транши, все сразу");
        if (open.Any(t => t.Status is not (TrancheStatus.Planned or TrancheStatus.NeedInfo))) throw new DomainException("Сначала дождитесь решения по траншу");
        if (ordered.Sum(l => l.Amount) != UndrawnAmount) throw new DomainException($"Сумма невыданных траншей должна остаться {UndrawnAmount:N0} ₽");
        var min = Math.Max(ProductCatalog.Get(Product).MinAmount, ApprovedAmount * LendingPolicy.MinTrancheShare);
        if (ordered.FirstOrDefault(l => l.Amount < min) is { } small) throw new DomainException($"Транш {small.No}: не меньше {min:N0} ₽");
        var previous = BusinessDate;
        foreach (var line in ordered)
        {
            if (line.PlannedOn <= previous) throw new DomainException(previous == BusinessDate ? $"Транш {line.No}: дата уже прошла" : $"Транш {line.No} должен идти позже предыдущего");
            previous = line.PlannedOn;
        }
        if (previous > DrawdownEnd) throw new DomainException($"Выбрать деньги нужно до {DrawdownEnd:dd.MM.yyyy}");
        if (ordered.Any(l => l.Purpose.Length is 0 or > 120 || l.Document.Length > 120)) throw new DomainException("У каждого транша — цель и документ, до 120 символов");
        return ordered;
    }

    private TranchePlanChange FindPlanChange(Guid id) => _planChanges.FirstOrDefault(c => c.Id == id) ?? throw new DomainException("Такого запроса нет");
}
