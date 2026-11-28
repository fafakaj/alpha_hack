using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Domain.Lending;

/// <summary>Строка плана траншей в заявке и оферте. Month — через сколько месяцев после выдачи; первый транш — всегда 0.</summary>
public sealed record PlannedTranche(int No, decimal Amount, int Month, string Purpose, string Document = "");

/// <summary>План траншей: правила состава. Решает клиент; банк и агент предлагают.</summary>
public static class TranchePlan
{
    public static bool Allowed(ProductCode product) => product is ProductCode.Growth or ProductCode.Secured;

    /// <summary>Проверить план заявки; вернуть в порядке номеров. Пусто — одной суммой.</summary>
    public static IReadOnlyList<PlannedTranche>? Validated(ProductCode product, decimal amount, int termMonths, IReadOnlyList<PlannedTranche>? plan)
    {
        if (plan is null || plan.Count <= 1) return null;
        var catalog = ProductCatalog.Get(product);
        if (!Allowed(product)) throw new DomainException($"«{catalog.Name}» выдаётся одной суммой");
        if (plan.Count > LendingPolicy.MaxTranches) throw new DomainException($"Траншей — не больше {LendingPolicy.MaxTranches}");
        var ordered = plan.OrderBy(t => t.No).ToList();
        if (!ordered.Select(t => t.No).SequenceEqual(Enumerable.Range(1, plan.Count))) throw new DomainException("Номера траншей — по порядку, с первого");
        if (ordered[0].Month != 0) throw new DomainException("Первый транш выдаётся сразу после подписания");
        for (var i = 1; i < ordered.Count; i++)
            if (ordered[i].Month <= ordered[i - 1].Month) throw new DomainException($"Транш {i + 1} должен идти позже предыдущего");
        if (ordered[^1].Month > LendingPolicy.DrawdownMonths) throw new DomainException($"Выбрать деньги нужно за {LendingPolicy.DrawdownMonths} мес.");
        if (ordered[^1].Month >= termMonths) throw new DomainException("Последний транш — раньше конца срока");
        var min = Math.Max(catalog.MinAmount, amount * LendingPolicy.MinTrancheShare);
        if (ordered.FirstOrDefault(t => t.Amount < min) is { } small) throw new DomainException($"Транш {small.No}: не меньше {min:N0} ₽");
        if (ordered.Any(t => decimal.Round(t.Amount, 2) != t.Amount)) throw new DomainException("Сумма транша — с точностью до копейки");
        if (ordered.Sum(t => t.Amount) != amount) throw new DomainException($"Сумма траншей — {ordered.Sum(t => t.Amount):N0} ₽, а сумма кредита — {amount:N0} ₽");
        if (ordered.Any(t => string.IsNullOrWhiteSpace(t.Purpose) || t.Purpose.Length > 120 || string.IsNullOrWhiteSpace(t.Document) || t.Document.Length > 120)) throw new DomainException("У каждого транша — цель и документ, до 120 символов");
        return ordered;
    }

    /// <summary>Контроферта на меньшую сумму: доли прежние, остаток округления — в последнем.</summary>
    public static IReadOnlyList<PlannedTranche>? Scaled(IReadOnlyList<PlannedTranche>? plan, ProductCode product, decimal from, decimal to, int termMonths)
    {
        if (plan is null || plan.Count == 0) return null;
        if (from == to && plan[^1].Month < termMonths) return plan;
        var scaled = plan.Select(t => t with { Amount = Math.Floor(t.Amount * to / from / 100_000m) * 100_000m }).ToList();
        scaled[^1] = scaled[^1] with { Amount = to - scaled.SkipLast(1).Sum(t => t.Amount) };
        try
        {
            return Validated(product, to, termMonths, scaled);
        }
        catch (DomainException)
        {
            return null; // на такой сумме план не проходит правила — кредит одной суммой
        }
    }

    /// <summary>Плата за невыбранное за месяц.</summary>
    public static decimal UndrawnFee(decimal undrawn) => LendingPolicy.Round(undrawn * LendingPolicy.UndrawnFeeRate / 12);

    /// <summary>Полный график при плане: те же строки, что построит кредит, если транши выберут в срок.</summary>
    public static IReadOnlyList<PlannedPayment> Schedule(IReadOnlyList<PlannedTranche> plan, decimal rate, int months, DateOnly openedOn)
    {
        var rows = new List<PlannedPayment>();
        decimal principal = 0;
        for (var k = 0; k < plan.Count; k++)
        {
            principal += plan[k].Amount;
            var first = plan[k].Month + 1;
            var until = k + 1 < plan.Count ? plan[k + 1].Month : months;
            var undrawn = plan.Skip(k + 1).Sum(t => t.Amount);
            foreach (var row in AnnuitySchedule.Tail(principal, rate, openedOn, first, months, openedOn.AddMonths(first - 1), 0, fee: due => due <= openedOn.AddMonths(LendingPolicy.DrawdownMonths) ? UndrawnFee(undrawn) : 0).Take(until - first + 1))
            {
                rows.Add(row);
                principal -= row.Principal;
            }
        }
        return rows;
    }
}

public enum TrancheAdvice
{
    Parts,
    Single,
    Either,
}

/// <summary>Исходные условия для повторного расчёта совета.</summary>
public sealed record TrancheAdviceInputs(decimal Rate, DateOnly Date, bool NeedAllNow, IReadOnlyList<PlannedTranche>? Plan);

/// <summary>Совет «частями или одной суммой» и числа, на которых он держится. IsExample — дат клиент не вводил, план показан для примера.</summary>
public sealed record TrancheAdviceResult(TrancheAdvice Advice, IReadOnlyList<PlannedTranche> Plan, bool IsExample, decimal InterestSingle, decimal InterestParts, decimal UndrawnFee, decimal Benefit, IReadOnlyList<string> Reasons, TrancheAdviceInputs? Inputs = null);

public enum TrancheAdviceChoice
{
    Applied,
    Changed,
    Declined,
}

/// <summary>Что показали и что сделали с советом — для метрик и журнала.</summary>
public sealed record TrancheAdviceRecord(TrancheAdvice Advice, decimal Benefit, TrancheAdviceChoice Choice, string? Reason = null, TrancheAdviceInputs? Inputs = null)
{
    public string AdviceText => Advice switch { TrancheAdvice.Parts => "частями", TrancheAdvice.Single => "одной суммой", _ => "без разницы" };
    public string ChoiceText => Choice switch { TrancheAdviceChoice.Applied => "применён", TrancheAdviceChoice.Changed => "план изменён", _ => "отклонён" };
}

/// <summary>Совет по правилам, без ИИ. Транши — опция для всех: совет ничего не запрещает.</summary>
public static class TrancheAdvisor
{
    public const decimal MinAmount = 5_000_000m, MinBenefitShare = 0.005m;

    private static readonly string[] Staged = ["Открытие новой точки", "Расширение производства", "Модернизация производства", "Крупный проект"];
    private static readonly string[] OneOff = ["Покупка транспорта", "Покупка недвижимости"];

    /// <returns>null — продукт выдаётся только одной суммой.</returns>
    public static TrancheAdviceResult? Advise(ProductCode product, decimal amount, int termMonths, decimal rate, string purpose, DateOnly today, IReadOnlyList<PlannedTranche>? plan = null, bool needAllNow = false)
    {
        if (!TranchePlan.Allowed(product)) return null;
        var own = TranchePlan.Validated(product, amount, termMonths, plan);
        var shown = own ?? Example(product, amount, termMonths, purpose);
        var single = AnnuitySchedule.Build(amount, rate, termMonths, today).Sum(r => r.Interest);
        if (shown is null)
            return new(TrancheAdvice.Single, [], false, single, single, 0, 0, ["Сумма мала для частей: транш — не меньше минимума продукта"]);
        var parts = TranchePlan.Schedule(shown, rate, termMonths, today);
        var (interest, fee) = (parts.Sum(r => r.Interest), parts.Sum(r => r.Fee));
        var benefit = single - interest - fee;
        var staged = Staged.Contains(purpose);
        var oneOff = OneOff.Contains(purpose);
        var enough = benefit > amount * MinBenefitShare;
        var reasons = new List<string>
        {
            staged ? $"Цель «{purpose}» обычно идёт этапами" : oneOff ? $"Цель «{purpose}» — разовая покупка" : $"По цели «{purpose}» этапов не видно",
            benefit > 0 ? $"Частями процентов меньше на {single - interest:N0} ₽, плата за невыбранное — {fee:N0} ₽, выгода — {benefit:N0} ₽" : "Частями не дешевле: плата за невыбранное съедает экономию",
        };
        if (needAllNow) reasons.Add("Вы указали, что вся сумма нужна сразу");
        if (amount < MinAmount) reasons.Add($"Сумма меньше {MinAmount:N0} ₽");
        if (own is null) reasons.Add("Даты этапов не указаны: план показан для примера");
        var forParts = staged && amount >= MinAmount && enough;
        var forSingle = needAllNow || oneOff || !enough || amount < MinAmount;
        // Противоречие: за части — цель и выгода, но деньги нужны сразу; или разовая цель, а клиент сам разбил её на выгодные этапы
        var conflict = staged && enough && needAllNow || oneOff && own is not null && enough;
        var advice = conflict ? TrancheAdvice.Either : forParts ? TrancheAdvice.Parts : forSingle ? TrancheAdvice.Single : TrancheAdvice.Either;
        return new(advice, shown, own is null, single, interest, fee, benefit, reasons);
    }

    /// <summary>Пример плана 45 / 30 / 25%: сразу, через 3 и 6 месяцев. Даты — не прогноз, а образец.</summary>
    private static IReadOnlyList<PlannedTranche>? Example(ProductCode product, decimal amount, int termMonths, string purpose)
    {
        decimal Part(decimal share) => Math.Floor(amount * share / 100_000m) * 100_000m;
        var (a, b) = (Part(0.45m), Part(0.30m));
        var min = Math.Max(ProductCatalog.Get(product).MinAmount, amount * LendingPolicy.MinTrancheShare);
        if (Math.Min(a, Math.Min(b, amount - a - b)) < min || termMonths <= 6)
        {
            var first = Math.Floor(amount / 2);
            if (first < min || termMonths <= 1) return null;
            return TranchePlan.Validated(product, amount, termMonths, [new(1, first, 0, purpose, "Договор"), new(2, amount - first, Math.Min(3, termMonths - 1), purpose, "Акт по этапу")]);
        }
        try
        {
            return TranchePlan.Validated(product, amount, termMonths,
                [new(1, a, 0, purpose, "Договор"), new(2, b, 3, purpose, "Акт по первому этапу"), new(3, amount - a - b, 6, purpose, "Акт по второму этапу")]);
        }
        catch (DomainException)
        {
            return null;
        }
    }
}

public enum TrancheStatus
{
    Planned,
    Requested,
    NeedInfo,
    Approved,
    Disbursed,
    Declined,
    Cancelled,
    Expired,
}

public enum TrancheDocumentKind
{
    /// <summary>Основание для этого транша: договор, счёт.</summary>
    Basis,

    /// <summary>Чем подтверждены траты прошлого транша.</summary>
    UsageProof,
}

public sealed class TrancheDocument
{
    private TrancheDocument() => FileName = ContentType = string.Empty; // для EF Core

    public TrancheDocument(Guid id, int trancheNo, TrancheDocumentKind kind, string fileName, string contentType, long size, DateTimeOffset at)
    {
        (Id, TrancheNo, Kind, FileName, ContentType, SizeBytes, UploadedAt) = (id, trancheNo, kind, fileName, contentType, size, at);
    }

    public Guid Id { get; private set; }

    /// <summary>У основания — сам транш, у подтверждения — транш, траты которого подтверждены.</summary>
    public int TrancheNo { get; private set; }
    public TrancheDocumentKind Kind { get; private set; }
    public string FileName { get; private set; }
    public string ContentType { get; private set; }
    public long SizeBytes { get; private set; }
    public DateTimeOffset UploadedAt { get; private set; }
}

public sealed class Tranche
{
    private Tranche() => Purpose = Document = string.Empty; // для EF Core

    internal Tranche(PlannedTranche plan, DateOnly openedOn)
    {
        Id = Guid.CreateVersion7();
        (No, Amount, Purpose, Document, PlannedOn, Status) = (plan.No, plan.Amount, plan.Purpose, plan.Document, openedOn.AddMonths(plan.Month), TrancheStatus.Planned);
    }

    public Guid Id { get; private set; }
    public int No { get; private set; }
    public decimal Amount { get; private set; }
    public DateOnly PlannedOn { get; private set; }
    public string Purpose { get; private set; }
    public string Document { get; private set; }
    public TrancheStatus Status { get; internal set; }
    public DateTimeOffset? RequestedAt { get; internal set; }
    public string? FirstSignedBy { get; internal set; }
    public string? FirstSignedLogin { get; internal set; }
    public string? DecidedBy { get; internal set; }
    public DateOnly? DisbursedOn { get; internal set; }
    public string? Comment { get; internal set; }

    internal void Change(PlannedTranche plan, DateOnly openedOn) =>
        (Amount, PlannedOn, Purpose, Document) = (plan.Amount, openedOn.AddMonths(plan.Month), plan.Purpose, plan.Document);

    /// <summary>Ещё может быть выдан: держит лимит клиента и плату за невыбранное.</summary>
    public bool IsOpen => Status is TrancheStatus.Planned or TrancheStatus.Requested or TrancheStatus.NeedInfo or TrancheStatus.Approved;
}

/// <summary>Условие выдачи транша: выполнено или что сделать.</summary>
public sealed record TrancheCheck(string Code, bool Passed, string Text);

/// <summary>Свежие данные для проверки транша: стоп-факторы и лимиты по движку решений.</summary>
public sealed record TrancheFacts(IReadOnlyList<string> StopFactors, decimal Limit, decimal? CollateralCap);

// Транши (J2)
public sealed partial class Loan
{
    private readonly List<Tranche> _tranches = [];
    private readonly List<TrancheDocument> _trancheDocuments = [];
    private readonly List<Tranche> _disbursed = [];

    public IReadOnlyList<Tranche> Tranches => _tranches;
    public IReadOnlyList<TrancheDocument> TrancheDocuments => _trancheDocuments;

    /// <summary>Утверждено, но ещё не выдано.</summary>
    public decimal UndrawnAmount => _tranches.Where(t => t.IsOpen).Sum(t => t.Amount);
    public DateOnly DrawdownEnd => OpenedOn.AddMonths(LendingPolicy.DrawdownMonths);

    /// <summary>Выданные в этом изменении транши: в той же транзакции агенту начисляется вознаграждение.</summary>
    public IReadOnlyList<Tranche> TakeDisbursedTranches()
    {
        var disbursed = _disbursed.ToList();
        _disbursed.Clear();
        return disbursed;
    }

    private void OpenTranches(IReadOnlyList<PlannedTranche>? plan)
    {
        if (plan is null || IsRevolving) return;
        _tranches.AddRange(plan.Select(t => new Tranche(t, OpenedOn)));
        (_tranches[0].Status, _tranches[0].DisbursedOn) = (TrancheStatus.Disbursed, OpenedOn);
    }

    public Tranche FindTranche(int no) => _tranches.FirstOrDefault(t => t.No == no) ?? throw new DomainException($"Транша {no} в договоре нет");

    /// <summary>Что выполнено для выдачи транша, а что нет. Стоп-факторы и лимиты — по свежим данным.</summary>
    public IReadOnlyList<TrancheCheck> CheckTranche(int no, TrancheFacts facts)
    {
        var tranche = FindTranche(no);
        var previous = _tranches.Where(t => t.No < no && t.Status == TrancheStatus.Disbursed).MaxBy(t => t.No)!;
        var notReached = _tranches.FirstOrDefault(t => t.No < no && t.IsOpen);
        var proof = _trancheDocuments.Any(d => d.TrancheNo == previous.No && d.Kind == TrancheDocumentKind.UsageProof);
        var basis = _trancheDocuments.Any(d => d.TrancheNo == no && d.Kind == TrancheDocumentKind.Basis);
        var other = _tranches.FirstOrDefault(t => t.No != no && t.Status is TrancheStatus.Requested or TrancheStatus.Approved);
        var total = PrincipalOutstanding + tranche.Amount;
        return
        [
            new("NO_OVERDUE", DaysPastDue == 0 && PenaltyDue == 0 && Status is not LoanStatus.Default, DaysPastDue == 0 && PenaltyDue == 0 ? "Просрочки нет" : "Погасите просрочку и пени"),
            new("ORDER", notReached is null, notReached is null ? "Предыдущие транши выданы" : $"Сначала транш {notReached.No}"),
            new("PREVIOUS_PROVEN", proof, proof ? $"Траты транша {previous.No} подтверждены" : $"Загрузите документ о тратах транша {previous.No}"),
            new("BASIS", basis, basis ? "Основание приложено" : $"Приложите документ: {(tranche.Document.Length > 0 ? tranche.Document : "договор или счёт")}"),
            new("STOP_FACTORS", facts.StopFactors.Count == 0, facts.StopFactors.Count == 0 ? "Стоп-факторов нет" : facts.StopFactors[0]),
            new("LIMIT", total <= facts.Limit, total <= facts.Limit ? "Лимит на клиента позволяет" : $"С этим траншем долг — {total:N0} ₽, лимит сейчас — {facts.Limit:N0} ₽"),
            new("COLLATERAL", facts.CollateralCap is not { } cap || total <= cap, facts.CollateralCap is not { } c || total <= c ? "Залога хватает" : $"Залога хватает на {c:N0} ₽"),
            new("PERIOD", BusinessDate < DrawdownEnd, BusinessDate < DrawdownEnd ? $"Выбрать можно до {DrawdownEnd:dd.MM.yyyy}" : $"Период выборки закончился {DrawdownEnd:dd.MM.yyyy}"),
            new("ONE_AT_A_TIME", other is null, other is null ? "Других запросов нет" : $"Транш {other.No} уже на решении"),
        ];
    }

    public void AttachTrancheDocument(TrancheDocument document)
    {
        FindTranche(document.TrancheNo);
        if (_trancheDocuments.Count >= 20) throw new DomainException("Слишком много документов в кредите");
        _trancheDocuments.Add(document);
    }

    public void RequestTranche(int no, TrancheFacts facts, DateTimeOffset now)
    {
        var tranche = FindTranche(no);
        if (tranche.Status is not (TrancheStatus.Planned or TrancheStatus.NeedInfo)) throw new DomainException(tranche.Status == TrancheStatus.Requested ? "Транш уже запрошен" : "Этот транш запросить нельзя");
        EnsureChecks(no, facts);
        (tranche.Status, tranche.RequestedAt, tranche.Comment) = (TrancheStatus.Requested, now, null);
    }

    /// <summary>Клиент отказывается от невыданного транша: плата за него больше не начисляется.</summary>
    public void CancelTranche(int no, DateTimeOffset now)
    {
        var tranche = FindTranche(no);
        if (!tranche.IsOpen) throw new DomainException("Этот транш уже выдан или закрыт");
        Release(tranche, TrancheStatus.Cancelled, now);
        Refresh();
    }

    /// <summary>Одобрить и выдать. Транш от порога или красный сигнал — две подписи.</summary>
    public void ApproveTranche(int no, TrancheFacts facts, string analyst, string login, string? comment, bool twoSignatures, DateTimeOffset now)
    {
        var tranche = Requested(no);
        EnsureChecks(no, facts);
        if (twoSignatures && tranche.FirstSignedLogin is null)
        {
            (tranche.FirstSignedBy, tranche.FirstSignedLogin) = (analyst, login);
            return;
        }
        if (twoSignatures && tranche.FirstSignedLogin == login) throw new DomainException("Вторую подпись ставит другой сотрудник");
        (tranche.DecidedBy, tranche.Comment) = (analyst, comment);
        tranche.Status = TrancheStatus.Approved;
        Disburse(tranche, now);
    }

    public void AskTrancheInfo(int no, string analyst, string? comment)
    {
        if (string.IsNullOrWhiteSpace(comment)) throw new DomainException("Напишите клиенту, какой документ нужен");
        var tranche = Requested(no);
        (tranche.Status, tranche.DecidedBy, tranche.Comment, tranche.FirstSignedBy, tranche.FirstSignedLogin) = (TrancheStatus.NeedInfo, analyst, comment.Trim(), null, null);
    }

    public void DeclineTranche(int no, string analyst, string? comment, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(comment)) throw new DomainException("Напишите клиенту причину отказа");
        var tranche = Requested(no);
        (tranche.DecidedBy, tranche.Comment) = (analyst, comment.Trim());
        Release(tranche, TrancheStatus.Declined, now);
        Refresh();
    }

    private Tranche Requested(int no)
    {
        var tranche = FindTranche(no);
        return tranche.Status == TrancheStatus.Requested ? tranche : throw new DomainException("По траншу нет запроса, который ждёт решения");
    }

    private void EnsureChecks(int no, TrancheFacts facts)
    {
        if (CheckTranche(no, facts).FirstOrDefault(c => !c.Passed) is { } failed) throw new DomainException(failed.Text);
    }

    private void Disburse(Tranche tranche, DateTimeOffset now)
    {
        var carry = AccruedToday;
        var (principal, rows) = (FuturePrincipal + tranche.Amount, FutureRows());
        (tranche.Status, tranche.DisbursedOn) = (TrancheStatus.Disbursed, BusinessDate);
        _disbursed.Add(tranche);
        RebuildTail(principal, rows, carry);
        PrincipalOutstanding += tranche.Amount;
        Log(new LoanOperation(_operations.Count + 1, BusinessDate, now, LoanOperationKind.Disbursement, LoanActor.System) { Amount = tranche.Amount, Principal = tranche.Amount, Note = $"Транш {tranche.No}" });
        Refresh();
    }

    /// <summary>Невыбранное больше не держим: плата уходит из графика, долг не меняется.</summary>
    private void Release(Tranche tranche, TrancheStatus status, DateTimeOffset now)
    {
        var (principal, rows, carry) = (FuturePrincipal, FutureRows(), AccruedToday);
        tranche.Status = status;
        if (rows.Count > 0 && principal > 0) RebuildTail(principal, rows, carry);
    }

    private void ExpireTranches(DateTimeOffset now)
    {
        if (BusinessDate < DrawdownEnd) return;
        foreach (var tranche in _tranches.Where(t => t.IsOpen).ToList()) Release(tranche, TrancheStatus.Expired, now);
    }

    /// <summary>Пересчитать остаток графика с сегодняшнего дня; срок окончания прежний.</summary>
    private void RebuildTail(decimal principal, List<LoanScheduleItem> rows, decimal carry)
    {
        var grace = rows.TakeWhile(r => r.Principal == 0).Count();
        var tail = Tail(principal, rows[0].No, rows[^1].No, BusinessDate, carry, grace < rows.Count ? grace : 0, null, rows.Sum(r => r.AccruedInterest), rows.Sum(r => r.AccruedFee));
        Reschedule(tail);
        (AccrualFrom, AccruedCarry) = (carry == 0 ? null : BusinessDate, carry);
    }

    private decimal UndrawnFee(DateOnly due) => due <= DrawdownEnd ? TranchePlan.UndrawnFee(UndrawnAmount) : 0;
}
