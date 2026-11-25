using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using static AlfaVovremya.Domain.Tests.J03ServicingTests;

namespace AlfaVovremya.Domain.Tests;

/// <summary>J2-R12: план после подписания меняется только через аналитика и новую подпись клиента.</summary>
public class J02PlanChangeTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 12, 0, 0, TimeSpan.FromHours(3));
    private static readonly LoanActor Owner = new("Клиент", ActorRole.Client, "165552601875");
    private static readonly TrancheFacts Good = new([], 100_000_000, null);

    private static readonly PlannedTranche[] Plan =
    [
        new(1, 20_000_000, 0, "Станки", "Договор поставки"),
        new(2, 15_000_000, 3, "Монтаж", "Акт монтажа"),
        new(3, 10_000_000, 6, "Пуск", "Акт пуска"),
    ];

    private static Loan Issue() => Open(45_000_000, 0.21m, 60, ProductCode.Secured, Plan);

    private static PlanChangeLine[] Moved(Loan loan) =>
        [new(2, 12_000_000, loan.OpenedOn.AddMonths(4), "Монтаж", "Акт монтажа"), new(3, 13_000_000, loan.OpenedOn.AddMonths(8), "Пуск", "Акт пуска")];

    [Fact]
    public void J2_R12_plan_changes_only_after_analyst_and_new_signature()
    {
        var loan = Issue();
        var schedule = loan.CurrentSchedule.Select(i => i.Total).ToList();
        var change = loan.RequestPlanChange(Moved(loan), "Подрядчик сдвинул монтаж", Owner, Now);
        Assert.Equal(15_000_000, loan.FindTranche(2).Amount); // запрос ничего не меняет
        Assert.Throws<DomainException>(() => loan.SignPlanChange(change.Id, change.Fingerprint, Owner, Now)); // без аналитика подписывать нечего

        loan.DecidePlanChange(change.Id, true, "Аналитик", null, Now);
        Assert.Equal(15_000_000, loan.FindTranche(2).Amount); // согласие банка — тоже
        Assert.Single(loan.TakeDecidedPlanChanges()); // клиенту — уведомление

        loan.SignPlanChange(change.Id, change.Fingerprint, Owner, Now);
        Assert.Equal([12_000_000m, 13_000_000m], loan.Tranches.Where(t => t.No > 1).Select(t => t.Amount));
        Assert.Equal(loan.OpenedOn.AddMonths(4), loan.FindTranche(2).PlannedOn);
        Assert.Equal((PlanChangeStatus.Signed, 45_000_000m), (change.Status, loan.Tranches.Sum(t => t.Amount)));
        Assert.Equal(schedule, loan.CurrentSchedule.Select(i => i.Total)); // даты будущих траншей график не меняют
        Assert.Empty(loan.Reconcile());
    }

    [Fact]
    public void J2_R12_client_signs_exactly_what_the_analyst_approved()
    {
        var loan = Issue();
        var change = loan.RequestPlanChange(Moved(loan), "Сдвиг", Owner, Now);
        loan.DecidePlanChange(change.Id, true, "Аналитик", null, Now);
        Assert.Throws<DomainException>(() => loan.SignPlanChange(change.Id, "другой отпечаток", Owner, Now));
        Assert.Equal(15_000_000, loan.FindTranche(2).Amount);
    }

    [Fact]
    public void J2_R12_contract_amount_and_issued_tranche_cannot_change()
    {
        var loan = Issue();
        var lines = Moved(loan);
        void Refused(params PlanChangeLine[] plan) => Assert.Throws<DomainException>(() => loan.RequestPlanChange(plan, "Причина", Owner, Now));
        Refused(lines[0] with { Amount = 20_000_000 }, lines[1]); // договор стал бы больше
        Refused(lines[0]); // транш потеряли
        Refused(new PlanChangeLine(1, 20_000_000, loan.OpenedOn.AddMonths(1), "Станки"), lines[0], lines[1]); // выданный
        Refused(lines[0] with { PlannedOn = loan.OpenedOn }, lines[1]); // дата прошла
        Refused(lines[0] with { PlannedOn = lines[1].PlannedOn }, lines[1]); // не по порядку
        Refused(lines[0], lines[1] with { PlannedOn = loan.OpenedOn.AddMonths(13) }); // после периода выборки
        Refused(lines[0] with { Amount = 2_000_000 }, lines[1] with { Amount = 23_000_000 }); // мельче минимума
        Refused(lines[0] with { Purpose = " " }, lines[1]);
        Refused([.. loan.Tranches.Where(t => t.IsOpen).Select(t => new PlanChangeLine(t.No, t.Amount, t.PlannedOn, t.Purpose, t.Document))]); // то же самое
        Assert.Throws<DomainException>(() => loan.RequestPlanChange(lines, " ", Owner, Now));
        Assert.Empty(loan.PlanChanges);
    }

    [Fact]
    public void J2_R12_one_open_change_blocks_tranche_request_until_signed_or_withdrawn()
    {
        var loan = Issue();
        var change = loan.RequestPlanChange(Moved(loan), "Сдвиг", Owner, Now);
        Assert.Throws<DomainException>(() => loan.RequestPlanChange(Moved(loan), "Ещё раз", Owner, Now));
        loan.AttachTrancheDocument(new TrancheDocument(Guid.NewGuid(), 1, TrancheDocumentKind.UsageProof, "акт.pdf", "application/pdf", 1, Now));
        loan.AttachTrancheDocument(new TrancheDocument(Guid.NewGuid(), 2, TrancheDocumentKind.Basis, "договор.pdf", "application/pdf", 1, Now));
        Assert.Throws<DomainException>(() => loan.RequestTranche(2, Good, Now));
        loan.CancelPlanChange(change.Id);
        loan.RequestTranche(2, Good, Now);
        Assert.Contains("решения по траншу", loan.PlanChangeProblem);
    }

    [Fact]
    public void J2_R12_decline_needs_reason_and_actions_explain_themselves()
    {
        var loan = Issue();
        var change = loan.RequestPlanChange(Moved(loan), "Сдвиг", Owner, Now);
        var analyst = ActionCatalog.For(loan, ActorRole.Underwriter);
        Assert.True(analyst.Single(a => a.Code == LoanAction.DecidePlanChange).Allowed);
        Assert.Throws<DomainException>(() => loan.DecidePlanChange(change.Id, false, "Аналитик", " ", Now));
        loan.DecidePlanChange(change.Id, false, "Аналитик", "Срок стройки не подтверждён", Now);
        Assert.Throws<DomainException>(() => loan.DecidePlanChange(change.Id, true, "Аналитик", null, Now));
        var client = ActionCatalog.For(loan, ActorRole.Client);
        Assert.True(client.Single(a => a.Code == LoanAction.ChangePlan).Allowed);
        Assert.Equal("Плана, который ждёт подписи, нет", client.Single(a => a.Code == LoanAction.SignPlan).Reason);
    }

    [Fact]
    public void J2_R12_giving_up_a_tranche_withdraws_the_change()
    {
        var loan = Issue();
        var change = loan.RequestPlanChange(Moved(loan), "Сдвиг", Owner, Now);
        loan.CancelTranche(3, Now);
        Assert.Equal(PlanChangeStatus.Cancelled, change.Status);
    }
}
