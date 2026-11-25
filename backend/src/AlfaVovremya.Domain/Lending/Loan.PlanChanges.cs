using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Domain.Lending;

public sealed record TrancheAmendment(Guid Id, IReadOnlyList<PlannedTranche> Plan, string Analyst, DateTimeOffset ProposedAt,
    string? SignedBy = null, DateTimeOffset? SignedAt = null);

public sealed record TrancheAmendments(IReadOnlyList<TrancheAmendment> Items);

public sealed partial class Loan
{
    public TrancheAmendments? PlanChanges { get; private set; }

    public void ProposePlan(IReadOnlyList<PlannedTranche> plan, string analyst, DateTimeOffset now)
    {
        var checkedPlan = CheckAmendment(plan);
        var changes = PlanChanges?.Items ?? [];
        if (changes.LastOrDefault() is { SignedAt: null } pending && pending.Plan.SequenceEqual(checkedPlan)) return;
        PlanChanges = new([.. changes, new(Guid.CreateVersion7(), checkedPlan, analyst, now)]);
    }

    public void SignPlan(Guid proposal, string client, DateTimeOffset now)
    {
        var changes = PlanChanges?.Items ?? [];
        if (changes.FirstOrDefault(p => p.Id == proposal)?.SignedAt is not null) return;
        if (changes.LastOrDefault() is not { } pending || pending.Id != proposal)
            throw new StaleVersionException("Условия изменились. Откройте актуальную редакцию");
        var plan = CheckAmendment(pending.Plan);
        foreach (var t in plan)
            if (FindTranche(t.No).Status == TrancheStatus.Planned) FindTranche(t.No).Change(t, OpenedOn);
        PlanChanges = new([.. changes.SkipLast(1), pending with { SignedBy = client, SignedAt = now }]);
    }

    private IReadOnlyList<PlannedTranche> CheckAmendment(IReadOnlyList<PlannedTranche> plan)
    {
        if (Status == LoanStatus.Closed || BusinessDate > DrawdownEnd || _tranches.Count < 2 || plan.Count != _tranches.Count)
            throw new DomainException("Изменить можно оставшиеся этапы действующего договора в пределах периода выборки");
        var sorted = plan.OrderBy(t => t.No).ToArray();
        var changed = false;
        foreach (var item in sorted)
        {
            var current = FindTranche(item.No);
            if (item.Month is < 0 or > LendingPolicy.DrawdownMonths) throw new DomainException("Месяц транша вне периода выборки");
            if (current.Amount == item.Amount && current.Purpose == item.Purpose && current.Document == item.Document && current.PlannedOn == OpenedOn.AddMonths(item.Month)) continue;
            if (current.Status != TrancheStatus.Planned || OpenedOn.AddMonths(item.Month) < BusinessDate)
                throw new DomainException("Менять можно только будущие транши, по которым ещё не подан запрос");
            changed = true;
        }
        if (!changed) throw new DomainException("Предложенный план совпадает с договором");
        return TranchePlan.Validated(Product, ApprovedAmount, TermMonths, sorted) ?? throw new DomainException("Укажите план этапов");
    }
}
