using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Domain.Tests;

/// <summary>J3: жизнь кредита после выдачи.</summary>
public class J03LoanTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 12, 0, 0, TimeSpan.FromHours(3));
    private static readonly LoanActor Client = new("Клиент", ActorRole.Client, "165552601875");

    private static Loan Open(decimal amount = 1_200_000, decimal rate = 0.24m, int months = 12, DateTimeOffset? at = null)
    {
        var payment = Finance.AnnuityPayment(amount, rate, months);
        return Loan.Open(Guid.NewGuid(), "165552601875", ProductCode.Express, null, new Offer(amount, months, rate, payment, payment * months - amount), at ?? Now);
    }

    private static Loan Overdraft(decimal fee = 1_250) =>
        Loan.Open(Guid.NewGuid(), "165552601875", ProductCode.Overdraft, null, new Offer(500_000, 12, 0.25m, 0, 0, fee * 12, fee), Now);

    private static void Run(Loan loan, int days)
    {
        for (var i = 0; i < days; i++) loan.ProcessDay(loan.BusinessDate.AddDays(1), Now);
    }

    private static void RunTo(Loan loan, DateOnly day) => Run(loan, day.DayNumber - loan.BusinessDate.DayNumber);

    // ---------- График ----------

    [Theory]
    [InlineData(1_000_000, 0.24, 24)]
    [InlineData(333_333.33, 0.225, 7)]
    [InlineData(45_000_000, 0.21, 96)]
    [InlineData(300_000, 0.4, 36)]
    // verifies: J3-R5
    public void Schedule_repays_exactly_what_was_issued_and_matches_the_offer(decimal amount, decimal rate, int months)
    {
        var rows = AnnuitySchedule.Build(amount, rate, months, new DateOnly(2026, 11, 24));
        Assert.Equal(months, rows.Count);
        Assert.Equal(amount, rows.Sum(r => r.Principal));
        Assert.All(rows, r => Assert.True(r.Principal >= 0 && r.Interest >= 0));
        // Платёж — как в оферте; отличается только последний, на остаток округления
        Assert.All(rows.SkipLast(1), r => Assert.Equal(Finance.AnnuityPayment(amount, rate, months), r.Total));
        // Полкопейки округления платежа за 96 месяцев под 21% вырастают примерно до 1,2 ₽
        Assert.InRange(rows[^1].Total - rows[0].Total, -2m, 2m);
    }

    [Fact]
    public void Due_dates_follow_the_day_of_issue_through_short_months()
    {
        var dates = AnnuitySchedule.Build(100_000, 0.2m, 4, new DateOnly(2027, 12, 31)).Select(r => r.DueOn);
        // 2028 — високосный; после 29 февраля снова 31-е
        Assert.Equal([new(2028, 1, 31), new(2028, 2, 29), new(2028, 3, 31), new(2028, 4, 30)], dates);
    }

    [Fact]
    public void Issue_date_is_moscow_date()
    {
        Assert.Equal(new DateOnly(2026, 11, 25), Open(at: new DateTimeOffset(2026, 11, 24, 21, 30, 0, TimeSpan.Zero)).OpenedOn);
    }

    // ---------- Платежи ----------

    [Fact]
    public void Paid_on_time_loan_goes_to_closed_without_penalty()
    {
        var loan = Open();
        while (loan.Status != LoanStatus.Closed)
        {
            RunTo(loan, loan.NextPayment!.DueOn);
            loan.Pay(loan.DueNow, Client, Now);
            Assert.Equal(0, loan.DaysPastDue);
        }
        Assert.Equal(new DateOnly(2027, 11, 24), loan.ClosedOn);
        Assert.Equal((0m, 0m, 0m, 0m), (loan.PrincipalOutstanding, loan.InterestDue, loan.PenaltyDue, loan.AdvanceBalance));
        Assert.DoesNotContain(loan.Operations, o => o.Kind == LoanOperationKind.Penalty);
        Assert.Empty(loan.Reconcile());
        Assert.Throws<DomainException>(() => loan.Pay(1, Client, Now));
        Assert.False(loan.ProcessDay(loan.BusinessDate.AddDays(1), Now));
    }

    [Fact]
    // verifies: J3-R6
    public void Payment_order_is_overdue_interest_overdue_principal_current_then_penalty()
    {
        var loan = Open();
        var first = loan.CurrentSchedule.First();
        var second = loan.CurrentSchedule.ElementAt(1);
        RunTo(loan, second.DueOn); // первый просрочен, второй наступил сегодня, накопились пени

        var p = loan.Pay(first.Interest, Client, Now);
        Assert.Equal((first.Interest, 0m, 0m), (p.Interest, p.Principal, p.Penalty));
        p = loan.Pay(first.Principal, Client, Now);
        Assert.Equal((0m, first.Principal, 0m), (p.Interest, p.Principal, p.Penalty));
        p = loan.Pay(second.Total, Client, Now);
        Assert.Equal((second.Interest, second.Principal, 0m), (p.Interest, p.Principal, p.Penalty));
        var penalty = loan.PenaltyDue;
        Assert.True(penalty > 0);
        p = loan.Pay(penalty + 100, Client, Now);
        Assert.Equal((penalty, 0m), (p.Penalty, loan.PenaltyDue));
        Assert.Equal(100, loan.AdvanceBalance);
        Assert.Empty(loan.Reconcile());
    }

    [Fact]
    // verifies: J3-R6
    public void Advance_waits_for_the_due_date_and_covers_it()
    {
        var loan = Open();
        var first = loan.NextPayment!;
        loan.Pay(first.Total, Client, Now);
        Assert.Equal((first.Total, 1_200_000m), (loan.AdvanceBalance, loan.PrincipalOutstanding));
        RunTo(loan, first.DueOn);
        Assert.True(first.IsPaid);
        Assert.Equal((0m, 0), (loan.AdvanceBalance, loan.DaysPastDue));
        Assert.Contains(loan.Operations, o => o.Kind == LoanOperationKind.AdvanceApplied && o.Amount == first.Total);
        Assert.Empty(loan.Reconcile());
    }

    [Fact]
    public void Same_key_pays_once_and_rejects_another_amount()
    {
        var loan = Open();
        var done = loan.Pay(1_000, Client, Now, "key-1");
        Assert.Same(done, loan.Pay(1_000, Client, Now, "key-1"));
        Assert.Equal(1_000, loan.AdvanceBalance);
        Assert.Throws<DomainException>(() => loan.Pay(2_000, Client, Now, "key-1"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(10.001)]
    [InlineData(99_000_000)]
    public void Wrong_amount_is_rejected_and_nothing_changes(decimal amount)
    {
        var loan = Open();
        Assert.Throws<DomainException>(() => loan.Pay(amount, Client, Now));
        Assert.Single(loan.Operations);
        Assert.Empty(loan.Reconcile());
    }

    // ---------- Просрочка ----------

    [Fact]
    // verifies: J3-R8
    public void Missed_payment_becomes_overdue_next_day_and_default_on_day_90()
    {
        var loan = Open();
        var due = loan.NextPayment!.DueOn;
        RunTo(loan, due);
        Assert.Equal((LoanStatus.Active, 0), (loan.Status, loan.DaysPastDue)); // в сам день платежа ещё не просрочка
        Run(loan, 1);
        Assert.Equal((LoanStatus.Overdue, 1), (loan.Status, loan.DaysPastDue));
        RunTo(loan, due.AddDays(89));
        Assert.Equal((LoanStatus.Overdue, 89), (loan.Status, loan.DaysPastDue));
        Run(loan, 1);
        Assert.Equal((LoanStatus.Default, 90), (loan.Status, loan.DaysPastDue));
        Assert.Empty(loan.Reconcile());

        // Из дефолта — только закрытие
        loan.Pay(loan.DueNow, Client, Now);
        Assert.Equal((LoanStatus.Default, 0), (loan.Status, loan.DaysPastDue));
    }

    [Fact]
    // verifies: J3-R7
    public void Penalty_is_daily_on_overdue_sum_without_compounding()
    {
        var loan = Open();
        var first = loan.NextPayment!;
        RunTo(loan, first.DueOn.AddDays(10));
        var daily = Math.Round(first.Total * 0.0005m, 2, MidpointRounding.AwayFromZero);
        Assert.Equal(daily * 10, loan.PenaltyDue);
    }

    [Fact]
    public void Repaid_overdue_returns_to_active_and_partial_does_not()
    {
        var loan = Open();
        var first = loan.NextPayment!;
        RunTo(loan, first.DueOn.AddDays(5));
        loan.Pay(first.Total - 1, Client, Now);
        Assert.Equal((LoanStatus.Overdue, 5), (loan.Status, loan.DaysPastDue));
        loan.Pay(1, Client, Now);
        Assert.Equal((LoanStatus.Active, 0), (loan.Status, loan.DaysPastDue));
        Assert.True(loan.PenaltyDue > 0); // пени остались долгом, но просрочки нет
    }

    // ---------- День ----------

    [Fact]
    public void Day_is_processed_once_and_cannot_be_skipped()
    {
        var loan = Open();
        RunTo(loan, loan.NextPayment!.DueOn.AddDays(3));
        var (operations, penalty) = (loan.Operations.Count, loan.PenaltyDue);
        Assert.False(loan.ProcessDay(loan.BusinessDate, Now));
        Assert.False(loan.ProcessDay(loan.BusinessDate.AddDays(-1), Now));
        Assert.Equal((operations, penalty), (loan.Operations.Count, loan.PenaltyDue));
        Assert.Throws<DomainException>(() => loan.ProcessDay(loan.BusinessDate.AddDays(2), Now));
    }

    [Fact]
    public void Overdraft_has_no_debt_at_start_and_closes_only_when_the_limit_term_ends()
    {
        var loan = Overdraft();
        Assert.Equal((0m, 500_000m, 12), (loan.PrincipalOutstanding, loan.ApprovedAmount, loan.CurrentSchedule.Count()));
        for (var i = 0; i < 12; i++)
        {
            Assert.Equal(LoanStatus.Active, loan.Status);
            RunTo(loan, loan.NextPayment!.DueOn);
            Assert.Equal(1_250, loan.FeeDue);
            loan.Pay(loan.DueNow, Client, Now);
        }
        Assert.Equal(LoanStatus.Closed, loan.Status);
        Assert.Empty(loan.Reconcile());
    }

    [Fact]
    public void Overdraft_without_fee_does_not_close_on_the_first_day()
    {
        var loan = Overdraft(fee: 0);
        Run(loan, 1);
        Assert.Equal(LoanStatus.Active, loan.Status);
    }

    [Fact]
    public void Transitions_table_covers_every_status_and_closed_is_final()
    {
        Assert.Equal(Enum.GetValues<LoanStatus>().Order(), LoanTransitions.Allowed.Keys.Order());
        Assert.Empty(LoanTransitions.Allowed[LoanStatus.Closed]);
        Assert.Throws<DomainException>(() => LoanTransitions.Ensure(LoanStatus.Default, LoanStatus.Active));
    }

    /// <summary>
    /// 1 000 случайных кредитов со случайным поведением: остатки не отрицательны и равны сумме операций, долг гасится ровно выданным.
    /// Зерно фиксировано — падение воспроизводится.
    /// </summary>
    [Fact]
    public void Properties_hold_for_1000_random_loans()
    {
        var random = new Random(20261124);
        var closed = 0;
        for (var n = 0; n < 1000; n++)
        {
            var amount = random.Next(300_000, 5_000_000) + random.Next(0, 100) / 100m;
            var loan = Open(amount, random.Next(150, 400) / 1000m, random.Next(3, 13), Now.AddDays(random.Next(0, 800)));
            for (var day = 0; day < 420 && loan.Status != LoanStatus.Closed; day++)
            {
                loan.ProcessDay(loan.BusinessDate.AddDays(1), Now);
                var roll = random.NextDouble();
                var max = loan.CurrentSchedule.Sum(i => i.Left) + loan.PenaltyDue - loan.AdvanceBalance;
                var pay = roll switch
                {
                    < 0.60 when loan.DueNow > 0 => loan.DueNow,                                    // платит, что наступило
                    < 0.65 when loan.DueNow > 1 => LendingPolicy.Round(loan.DueNow / 3),           // частично
                    > 0.995 => LendingPolicy.Round(max * (decimal)random.NextDouble()),            // вперёд
                    _ => 0,                                                                        // пропускает
                };
                if (pay > 0 && pay <= max) loan.Pay(pay, Client, Now);

                Assert.True(loan is { PrincipalOutstanding: >= 0, InterestDue: >= 0, FeeDue: >= 0, PenaltyDue: >= 0, AdvanceBalance: >= 0 }, $"кредит {n}, день {day}");
                Assert.Equal(loan.CurrentSchedule.Sum(i => i.Principal - i.PaidPrincipal), loan.PrincipalOutstanding);
            }
            Assert.Empty(loan.Reconcile());
            if (loan.Status != LoanStatus.Closed) continue;
            closed++;
            Assert.Equal(amount, loan.Operations.Where(o => o.Kind is LoanOperationKind.Payment or LoanOperationKind.AdvanceApplied).Sum(o => o.Principal));
            Assert.Equal((0m, 0m), (loan.AdvanceBalance, loan.PenaltyDue));
        }
        Assert.True(closed > 500, $"закрылось только {closed}: сценарий не доходит до конца");
    }
}

/// <summary>F2: имитация времени ведёт кредит теми же правилами.</summary>
public class J03SimulationTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 31, 12, 0, 0, TimeSpan.FromHours(3));

    private static Loan Open(int months = 12)
    {
        var payment = Finance.AnnuityPayment(1_200_000, 0.24m, months);
        return Loan.Open(Guid.NewGuid(), "165552601875", ProductCode.Express, null, new Offer(1_200_000, months, 0.24m, payment, 0), Now);
    }

    [Fact]
    public void Month_steps_land_on_due_dates_even_after_february()
    {
        var loan = Open();
        var dates = Enumerable.Range(0, 3).Select(_ =>
        {
            LoanSimulation.Run(loan, LoanSimulation.AfterMonths(loan, 1), PaymentBehaviour.Pay, Now);
            return loan.BusinessDate;
        }).ToList();
        Assert.Equal([new(2027, 2, 28), new(2027, 3, 31), new(2027, 4, 30)], dates);
        Assert.Equal(3, loan.CurrentSchedule.Count(i => i.IsPaid));
        Assert.All(loan.Operations.Where(o => o.Kind == LoanOperationKind.Payment), o => Assert.Equal(LoanSimulation.Actor.Name, o.Actor));
    }

    [Fact]
    public void Same_target_twice_changes_nothing()
    {
        var loan = Open();
        var until = LoanSimulation.AfterMonths(loan, 2);
        LoanSimulation.Run(loan, until, PaymentBehaviour.Partial, Now);
        var operations = loan.Operations.Count;
        LoanSimulation.Run(loan, until, PaymentBehaviour.Pay, Now);
        Assert.Equal(operations, loan.Operations.Count);
    }

    [Fact]
    public void Paying_to_the_end_closes_the_loan_and_stops()
    {
        var loan = Open(3);
        LoanSimulation.Run(loan, loan.BusinessDate.AddDays(LoanSimulation.MaxDays), PaymentBehaviour.Pay, Now);
        Assert.Equal((LoanStatus.Closed, new DateOnly(2027, 4, 30)), (loan.Status, loan.BusinessDate));
        Assert.Empty(loan.Reconcile());
        Assert.Equal("Кредит закрыт", LoanNextStep.For(loan).Title);
    }

    [Fact]
    public void Missing_goes_through_overdue_to_default()
    {
        var loan = Open();
        LoanSimulation.Run(loan, loan.OpenedOn.AddMonths(1).AddDays(1), PaymentBehaviour.Miss, Now);
        Assert.Equal((LoanStatus.Overdue, "Просрочка 1 дн."), (loan.Status, LoanNextStep.For(loan).Title));
        LoanSimulation.Run(loan, loan.OpenedOn.AddMonths(1).AddDays(LendingPolicy.DefaultAfterDays), PaymentBehaviour.Miss, Now);
        Assert.Equal(LoanStatus.Default, loan.Status);
        Assert.True(LoanNextStep.For(loan).Amount == loan.DueNow && loan.PenaltyDue > 0);
        Assert.Empty(loan.Reconcile());
    }
}
