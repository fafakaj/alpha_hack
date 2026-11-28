using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using static AlfaVovremya.Domain.Tests.J03ServicingTests;

namespace AlfaVovremya.Domain.Tests;

/// <summary>J2: план, выдача частями, проверки, плата за невыбранное, вознаграждение и совет.</summary>
public class J02TrancheTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 12, 0, 0, TimeSpan.FromHours(3));
    private static readonly DateOnly Today = new(2026, 11, 24);
    private static readonly TrancheFacts Good = new([], 100_000_000, null);

    private static readonly PlannedTranche[] Plan =
    [
        new(1, 20_000_000, 0, "Станки", "Договор поставки"),
        new(2, 15_000_000, 3, "Монтаж", "Акт монтажа"),
        new(3, 10_000_000, 6, "Пуск", "Акт пуска"),
    ];

    private static Loan Issue(decimal amount = 45_000_000, PlannedTranche[]? plan = null) => Open(amount, 0.21m, 60, ProductCode.Secured, plan ?? Plan);

    [Fact]
    public void First_tranche_requires_no_previous_usage_proof()
    {
        var checks = Issue().CheckTranche(1, new TrancheFacts([], 20_000_000m, 20_000_000m));
        Assert.True(Assert.Single(checks, c => c.Code == "LIMIT").Passed);
        Assert.True(Assert.Single(checks, c => c.Code == "COLLATERAL").Passed);
        Assert.True(Assert.Single(checks, c => c.Code == "PREVIOUS_PROVEN").Passed);
    }

    private static void Attach(Loan loan, int no)
    {
        loan.AttachTrancheDocument(new TrancheDocument(Guid.NewGuid(), no - 1, TrancheDocumentKind.UsageProof, "акт.pdf", "application/pdf", 1, Now));
        loan.AttachTrancheDocument(new TrancheDocument(Guid.NewGuid(), no, TrancheDocumentKind.Basis, "договор.pdf", "application/pdf", 1, Now));
    }

    private static void Disburse(Loan loan, int no)
    {
        Attach(loan, no);
        loan.RequestTranche(no, Good, Now);
        loan.ApproveTranche(no, Good, "Аналитик", "analyst", null, false, Now);
    }

    [Fact]
    public void J2_R12_client_signs_the_exact_amendment_before_the_plan_changes()
    {
        var loan = Issue();
        var original = loan.FindTranche(2).PlannedOn;
        var proposed = Plan.Select(t => t.No == 2 ? t with { Month = 4 } : t).ToArray();
        loan.ProposePlan(proposed, "analyst", Now);
        var first = loan.PlanChanges!.Items.Single().Id;
        Assert.Equal(original, loan.FindTranche(2).PlannedOn);
        proposed[1] = proposed[1] with { Month = 5 };
        loan.ProposePlan(proposed, "analyst", Now);
        Assert.Throws<StaleVersionException>(() => loan.SignPlan(first, "Клиент", Now));
        var last = loan.PlanChanges.Items.Last().Id;
        loan.SignPlan(last, "Клиент", Now);
        loan.SignPlan(last, "Клиент", Now.AddMinutes(1));
        Assert.Equal(loan.OpenedOn.AddMonths(5), loan.FindTranche(2).PlannedOn);
        Assert.Equal(Now, loan.PlanChanges.Items.Last().SignedAt);
        proposed[0] = proposed[0] with { Purpose = "Изменить выданный транш" };
        Assert.Throws<DomainException>(() => loan.ProposePlan(proposed, "analyst", Now));
    }

    // ---------- План ----------

    [Fact]
    public void J2_R1_plan_rules()
    {
        IReadOnlyList<PlannedTranche>? Check(ProductCode p, decimal amount, params PlannedTranche[] plan) => TranchePlan.Validated(p, amount, 60, plan);
        Assert.Throws<DomainException>(() => Check(ProductCode.Secured, 45_000_000, Plan[0], Plan[1] with { Document = " " }, Plan[2]));
        Assert.Equal(3, Check(ProductCode.Secured, 45_000_000, Plan)!.Count);
        Assert.Null(Check(ProductCode.Secured, 45_000_000, new PlannedTranche(1, 45_000_000, 0, "Всё"))); // один транш — это одна сумма
        Assert.Throws<DomainException>(() => Check(ProductCode.Express, 45_000_000, Plan));
        Assert.Throws<DomainException>(() => Check(ProductCode.Overdraft, 45_000_000, Plan));
        Assert.Throws<DomainException>(() => Check(ProductCode.Secured, 46_000_000, Plan));
        Assert.Throws<DomainException>(() => Check(ProductCode.Secured, 45_000_000, Plan[0] with { Month = 1 }, Plan[1], Plan[2]));
        Assert.Throws<DomainException>(() => Check(ProductCode.Secured, 45_000_000, Plan[0], Plan[1] with { Month = 7 }, Plan[2]));
        Assert.Throws<DomainException>(() => Check(ProductCode.Secured, 45_000_000, Plan[0], Plan[1], Plan[2] with { Month = 13 }));
        Assert.Throws<DomainException>(() => Check(ProductCode.Secured, 45_000_000, new PlannedTranche(1, 41_000_000, 0, "a"), new PlannedTranche(2, 4_000_000, 2, "b"))); // меньше минимума продукта
        Assert.Throws<DomainException>(() => Check(ProductCode.Secured, 45_000_000, Plan[0], Plan[1] with { Purpose = "" }, Plan[2]));
    }

    [Fact]
    public void J2_R2_counteroffer_keeps_the_shares_or_drops_the_plan()
    {
        var scaled = TranchePlan.Scaled(Plan, ProductCode.Secured, 45_000_000, 36_000_000, 60)!;
        Assert.Equal([16_000_000m, 12_000_000m, 8_000_000m], scaled.Select(t => t.Amount));
        Assert.Null(TranchePlan.Scaled(Plan, ProductCode.Secured, 45_000_000, 10_000_000, 60)); // транши стали бы меньше минимума
    }

    // ---------- Выдача ----------

    [Fact]
    public void J2_R7_interest_only_on_the_issued_part_until_the_second_tranche()
    {
        var loan = Issue();
        Assert.Equal((20_000_000m, 25_000_000m, 45_000_000m), (loan.PrincipalOutstanding, loan.UndrawnAmount, loan.ApprovedAmount));
        var first = loan.CurrentSchedule.First();
        Assert.Equal((350_000m, Math.Round(25_000_000m * 0.005m / 12, 2)), (first.Interest, first.Fee)); // 20 млн × 21% / 12
        RunTo(loan, new DateOnly(2027, 2, 24));
        for (var day = Today; loan.DueNow > 0; day = day.AddDays(1)) PayDue(loan);
        Assert.Equal(LoanStatus.Active, loan.Status);
    }

    [Fact]
    public void J2_R7_mid_period_tranche_charges_actual_days_and_keeps_the_end_date()
    {
        var loan = Issue();
        RunTo(loan, new DateOnly(2026, 12, 24));
        PayDue(loan);
        Run(loan, 10);
        var left = loan.PrincipalOutstanding;
        Disburse(loan, 2);
        // Период 24.12 → 24.01 — 31 день: 10 дней на прежний долг, 21 день на новый
        var expected = Math.Round(left * 0.21m * 10 / 365, 2, MidpointRounding.AwayFromZero) + Math.Round((left + 15_000_000) * 0.21m * 21 / 365, 2, MidpointRounding.AwayFromZero);
        var next = loan.CurrentSchedule.First(i => !i.IsPaid);
        Assert.Equal((expected, new DateOnly(2027, 1, 24)), (next.Interest, next.DueOn));
        Assert.Equal(new DateOnly(2031, 11, 24), loan.CurrentSchedule.Last().DueOn);
        Consistent(loan);
    }

    [Fact]
    public void J2_schedule_of_the_plan_equals_the_schedule_the_loan_lives_by()
    {
        // verifies: J2-R8
        var planned = TranchePlan.Schedule(Plan, 0.21m, 60, Today);
        var loan = Issue();
        foreach (var row in planned)
        {
            RunTo(loan, row.DueOn);
            var due = loan.CurrentSchedule.Single(i => i.No == row.No);
            Assert.Equal((row.Principal, row.Interest, row.Fee), (due.Principal, due.Interest, due.Fee));
            PayDue(loan);
            if (Plan.FirstOrDefault(t => t.No > 1 && t.Month == row.No) is { } tranche) Disburse(loan, tranche.No);
            Consistent(loan);
        }
        Assert.Equal(LoanStatus.Closed, loan.Status);
    }

    [Fact]
    public void J2_R5_each_condition_blocks_and_tells_what_to_do()
    {
        string[] Failed(Loan loan, int no, TrancheFacts facts) => loan.CheckTranche(no, facts).Where(c => !c.Passed).Select(c => c.Code).ToArray();
        var loan = Issue();
        Assert.Equal(["PREVIOUS_PROVEN", "BASIS"], Failed(loan, 2, Good));
        Attach(loan, 2);
        Assert.Empty(Failed(loan, 2, Good));
        Assert.Contains("ORDER", Failed(loan, 3, Good));
        Assert.Equal(["STOP_FACTORS"], Failed(loan, 2, Good with { StopFactors = ["Банкротство"] }));
        Assert.Equal(["LIMIT"], Failed(loan, 2, Good with { Limit = 34_000_000 }));
        Assert.Equal(["COLLATERAL"], Failed(loan, 2, Good with { CollateralCap = 30_000_000 }));
        loan.RequestTranche(2, Good, Now);
        Assert.Contains("ONE_AT_A_TIME", Failed(loan, 3, Good));
        Assert.Throws<DomainException>(() => loan.RequestTranche(2, Good, Now)); // двойной запрос

        var late = Issue();
        Attach(late, 2);
        Run(late, 40);
        Assert.Contains("NO_OVERDUE", Failed(late, 2, Good));
        Assert.Throws<DomainException>(() => late.RequestTranche(2, Good, Now));
    }

    [Fact]
    public void J2_R5_conditions_are_checked_again_at_the_decision()
    {
        var loan = Issue();
        Attach(loan, 2);
        loan.RequestTranche(2, Good, Now);
        Run(loan, 40); // пока аналитик думал, появилась просрочка
        Assert.Throws<DomainException>(() => loan.ApproveTranche(2, Good, "А", "a", null, false, Now));
    }

    [Fact]
    // verifies: J2-R3
    public void J2_R6_two_signatures_info_request_and_decline()
    {
        var loan = Issue();
        Attach(loan, 2);
        loan.RequestTranche(2, Good, Now);
        Assert.Throws<DomainException>(() => loan.AskTrancheInfo(2, "А", " "));
        loan.AskTrancheInfo(2, "А", "Нужна спецификация");
        loan.RequestTranche(2, Good, Now);
        loan.ApproveTranche(2, Good, "А", "a", null, true, Now);
        Assert.Equal(TrancheStatus.Requested, loan.FindTranche(2).Status);
        Assert.Throws<DomainException>(() => loan.ApproveTranche(2, Good, "А", "a", null, true, Now));
        loan.ApproveTranche(2, Good, "Б", "b", null, true, Now);
        Assert.Equal((TrancheStatus.Disbursed, 35_000_000m), (loan.FindTranche(2).Status, loan.PrincipalOutstanding));
        // Второе решение по выданному траншу невозможно
        Assert.Throws<DomainException>(() => loan.ApproveTranche(2, Good, "В", "c", null, false, Now));

        Attach(loan, 3);
        loan.RequestTranche(3, Good, Now);
        Assert.Throws<DomainException>(() => loan.DeclineTranche(3, "А", null, Now));
        loan.DeclineTranche(3, "А", "Этап не закончен", Now);
        Assert.Equal((0m, TrancheStatus.Declined), (loan.UndrawnAmount, loan.FindTranche(3).Status));
        Assert.All(loan.CurrentSchedule, i => Assert.Equal(0, i.Fee)); // платить за невыбранное больше не за что
        Consistent(loan);
    }

    [Fact]
    // verifies: J2-R3
    public void J2_R4_undrawn_tranches_expire_after_twelve_months()
    {
        var loan = Issue();
        while (loan.BusinessDate < loan.DrawdownEnd)
        {
            Run(loan, 1);
            PayDue(loan);
        }
        Assert.Equal((0m, TrancheStatus.Expired, TrancheStatus.Expired), (loan.UndrawnAmount, loan.FindTranche(2).Status, loan.FindTranche(3).Status));
        Assert.All(loan.CurrentSchedule.Where(i => !i.IsPaid), i => Assert.Equal(0, i.Fee));
        Consistent(loan);
        Assert.Throws<DomainException>(() => loan.RequestTranche(2, Good, Now));
    }

    [Fact]
    public void J2_client_can_give_up_the_rest_and_close_early()
    {
        var loan = Issue();
        Assert.Throws<DomainException>(() => loan.QuoteEarlyRepayment(null, EarlyRepaymentMode.ShorterTerm));
        loan.CancelTranche(2, Now);
        loan.CancelTranche(3, Now);
        var quote = loan.QuoteEarlyRepayment(null, EarlyRepaymentMode.ShorterTerm);
        loan.RepayEarly(null, EarlyRepaymentMode.ShorterTerm, quote.Total, new LoanActor("К", ActorRole.Client), Now);
        Assert.Equal(LoanStatus.Closed, loan.Status);
        Consistent(loan);
    }

    // ---------- Вознаграждение ----------

    [Theory]
    [InlineData(45_000_000)] // выше потолка: 225 000 → 150 000
    [InlineData(30_000_000)] // ровно потолок
    [InlineData(29_999_999)]
    [InlineData(9_000_001.37)]
    public void J2_R18_tranches_pay_the_agent_exactly_as_one_issue(decimal amount)
    {
        var random = new Random(7);
        for (var n = 0; n < 200; n++)
        {
            var a = Math.Round(amount * random.Next(10, 45) / 100m, 2);
            var b = Math.Round(amount * random.Next(10, 45) / 100m, 2);
            var parts = new[] { a, b, amount - a - b };
            decimal before = 0, paid = 0;
            foreach (var part in parts)
            {
                var fee = CommissionPolicy.ForTranche(before, part);
                Assert.True(fee >= 0);
                paid += fee;
                before += part;
            }
            Assert.Equal(CommissionPolicy.Calculate(amount), paid);
            Assert.True(paid <= CommissionPolicy.MaxAmount);
        }
    }

    [Fact]
    public void J2_R10_each_issued_tranche_gives_the_agent_a_commission()
    {
        var loan = Issue(30_000_000, [new(1, 10_000_000, 0, "a"), new(2, 10_000_000, 2, "b"), new(3, 10_000_000, 4, "c")]);
        Disburse(loan, 2);
        var commission = AgentCommission.For(loan, Assert.Single(loan.TakeDisbursedTranches()), Now)!;
        Assert.Equal((2, 50_000m, 10_000_000m), (commission.TrancheNo, commission.Amount, commission.BaseAmount));
        Assert.Empty(loan.TakeDisbursedTranches());
    }

    // ---------- Совет ----------

    private static TrancheAdviceResult Advise(string purpose, decimal amount = 45_000_000, PlannedTranche[]? plan = null, bool now = false) =>
        TrancheAdvisor.Advise(ProductCode.Secured, amount, 60, 0.21m, purpose, Today, plan, now)!;

    [Fact]
    public void J2_R13_staged_purpose_gets_parts_one_off_gets_single()
    {
        var staged = Advise("Модернизация производства", plan: Plan);
        Assert.Equal((TrancheAdvice.Parts, false), (staged.Advice, staged.IsExample));
        Assert.True(staged.Benefit > 45_000_000 * TrancheAdvisor.MinBenefitShare);
        Assert.Equal(TrancheAdvice.Single, Advise("Покупка недвижимости").Advice);
        Assert.Equal(TrancheAdvice.Single, TrancheAdvisor.Advise(ProductCode.Growth, 4_000_000, 36, 0.21m, "Открытие новой точки", Today)!.Advice); // меньше 5 млн
        Assert.Null(TrancheAdvisor.Advise(ProductCode.Express, 3_000_000, 24, 0.22m, "Ремонт", Today));
    }

    [Fact]
    public void J2_R13_contradiction_gives_no_recommendation()
    {
        Assert.Equal(TrancheAdvice.Either, Advise("Модернизация производства", plan: Plan, now: true).Advice);
        Assert.Equal(TrancheAdvice.Either, Advise("Покупка недвижимости", plan: Plan).Advice);
    }

    [Fact]
    public void J2_R15_without_dates_the_advice_is_marked_as_an_example()
    {
        var advice = Advise("Крупный проект");
        Assert.True(advice.IsExample);
        Assert.Equal(45_000_000, advice.Plan.Sum(t => t.Amount));
    }

    /// <summary>
    /// Пример из ТЗ без погашения долга: выгода около 1,79 млн ₽. По настоящему графику меньше — около 1,17 млн: одной суммой долг
    /// гасится раньше, и через полгода по траншам он больше примерно на миллион. Клиенту показываем второе число.
    /// </summary>
    [Fact]
    public void J2_R14_benefit_matches_the_manual_example()
    {
        var interest = 25_000_000m * 0.21m * 3 / 12 + 10_000_000m * 0.21m * 3 / 12;
        var fee = 3 * TranchePlan.UndrawnFee(25_000_000) + 3 * TranchePlan.UndrawnFee(10_000_000);
        Assert.Equal(1_837_500m, interest);
        Assert.InRange(fee, 43_749m, 43_751m);
        Assert.InRange(Advise("Модернизация производства", plan: Plan).Benefit, 1_100_000m, 1_250_000m);
    }
}
