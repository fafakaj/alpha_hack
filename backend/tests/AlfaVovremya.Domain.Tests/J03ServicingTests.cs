using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Domain.Tests;

/// <summary>J3: досрочное (R9), новый график (R10), овердрафт (R11), сторно (R12), сигналы (R13), корзины (R19), действия с причиной (F3).</summary>
public class J03ServicingTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 12, 0, 0, TimeSpan.FromHours(3));
    private static readonly LoanActor Client = new("Клиент", ActorRole.Client, "165552601875");
    private static readonly LoanActor Analyst = new("Аналитик", ActorRole.Underwriter, "analyst");

    internal static Loan Open(decimal amount = 1_200_000, decimal rate = 0.24m, int months = 12, ProductCode product = ProductCode.Express, IReadOnlyList<PlannedTranche>? plan = null)
    {
        var payment = Finance.AnnuityPayment(amount, rate, months);
        return Loan.Open(Guid.NewGuid(), "165552601875", product, "agent-1", new Offer(amount, months, rate, payment, 0, Tranches: plan), Now);
    }

    private static Loan Overdraft() =>
        Loan.Open(Guid.NewGuid(), "165552601875", ProductCode.Overdraft, null, new Offer(500_000, 12, 0.25m, 0, 0, 5_000, 416.67m), Now);

    internal static void RunTo(Loan loan, DateOnly day)
    {
        while (loan.BusinessDate < day && loan.ProcessDay(loan.BusinessDate.AddDays(1), Now)) { }
    }

    internal static void Run(Loan loan, int days) => RunTo(loan, loan.BusinessDate.AddDays(days));

    internal static void PayDue(Loan loan)
    {
        if (loan.DueNow > 0) loan.Pay(loan.DueNow, Client, Now);
    }

    internal static void Consistent(Loan loan)
    {
        Assert.Empty(loan.Reconcile());
        Assert.True(loan.PrincipalOutstanding >= 0 && loan.InterestDue >= 0 && loan.FeeDue >= 0 && loan.PenaltyDue >= 0 && loan.AdvanceBalance >= 0);
        Assert.Equal(loan.PrincipalOutstanding, loan.IsRevolving ? loan.PrincipalOutstanding : loan.CurrentSchedule.Sum(i => i.Principal - i.PaidPrincipal));
    }

    [Fact]
    public void Paying_the_whole_debt_closes_loan_and_nothing_more_can_be_paid()
    {
        var loan = Open();
        Run(loan, 10);
        var payoff = loan.QuoteEarlyRepayment(null, EarlyRepaymentMode.ShorterTerm).Total;
        // Не больше суммы закрытия: проценты за будущие месяцы графика не берём
        Assert.Equal(payoff, loan.MaxPayment);
        Assert.Throws<DomainException>(() => loan.Pay(payoff + 0.01m, Client, Now));
        loan.Pay(payoff, Client, Now);
        Assert.Equal((LoanStatus.Closed, 0m, 0m), (loan.Status, loan.PrincipalOutstanding, loan.AdvanceBalance));
        Assert.DoesNotContain(ActionCatalog.For(loan, ActorRole.Client), a => a.Allowed);
        Assert.Throws<DomainException>(() => loan.Pay(1m, Client, Now));
        Consistent(loan);
    }

    [Fact]
    public void Paying_part_ahead_then_rest_closes_loan()
    {
        var loan = Open();
        Run(loan, 10);
        loan.Pay(500_000m, Client, Now);
        Assert.Equal((LoanStatus.Active, 500_000m), (loan.Status, loan.AdvanceBalance));
        loan.Pay(loan.MaxPayment, Client, Now);
        Assert.Equal((LoanStatus.Closed, 0m), (loan.Status, loan.AdvanceBalance));
        Consistent(loan);
    }

    [Fact]
    public void Quoted_date_is_checked_even_if_partial_payment_total_is_unchanged()
    {
        var loan = Open();
        var quote = loan.QuoteEarlyRepayment(100_000m, EarlyRepaymentMode.SmallerPayment);
        Run(loan, 1);
        Assert.Equal(quote.Total, loan.QuoteEarlyRepayment(100_000m, quote.Mode).Total);
        Assert.Throws<StaleVersionException>(() => loan.RepayEarly(100_000m, quote.Mode, quote.Total, Client, Now, "partial", quote.BusinessDate));
        Assert.DoesNotContain(loan.Operations, o => o.IdempotencyKey == "partial");
    }

    [Fact]
    public void Full_repayment_after_past_due_payment_closes_defaulted_credit()
    {
        var loan = Open();
        Run(loan, 150);
        Assert.Equal(LoanStatus.Default, loan.Status);
        PayDue(loan);
        var quote = loan.QuoteEarlyRepayment(null, EarlyRepaymentMode.ShorterTerm);
        loan.RepayEarly(null, quote.Mode, quote.Total, Client, Now, "payoff", quote.BusinessDate);
        Assert.Equal(LoanStatus.Closed, loan.Status);
        Assert.False(loan.ProcessDay(loan.BusinessDate.AddDays(1), Now));
        Consistent(loan);
    }

    // ---------- Досрочное ----------

    [Fact]
    public void J3_R9_full_early_repayment_charges_interest_for_actual_days_and_closes_the_loan()
    {
        var loan = Open();
        RunTo(loan, new DateOnly(2026, 12, 24));
        PayDue(loan);
        Run(loan, 10);
        var quote = loan.QuoteEarlyRepayment(null, EarlyRepaymentMode.ShorterTerm);
        var interest = Math.Round(loan.PrincipalOutstanding * 0.24m * 10 / 365, 2, MidpointRounding.AwayFromZero);
        Assert.Equal((interest, loan.PrincipalOutstanding + interest), (quote.Interest, quote.Total));
        Assert.Equal(loan.CurrentSchedule.Where(i => !i.IsPaid).Sum(i => i.Interest) - interest, quote.Saving);
        loan.RepayEarly(null, EarlyRepaymentMode.ShorterTerm, quote.Total, Client, Now, "k");
        Assert.Equal((LoanStatus.Closed, loan.BusinessDate), (loan.Status, loan.ClosedOn));
        Consistent(loan);
        // Повтор с тем же ключом второй раз не списывает
        Assert.Equal(quote.Total, loan.RepayEarly(null, EarlyRepaymentMode.ShorterTerm, quote.Total, Client, Now, "k").Amount);
    }

    [Theory]
    [InlineData(EarlyRepaymentMode.ShorterTerm)]
    [InlineData(EarlyRepaymentMode.SmallerPayment)]
    public void J3_R9_partial_early_repayment_shortens_the_term_or_the_payment(EarlyRepaymentMode mode)
    {
        var loan = Open(months: 24);
        RunTo(loan, new DateOnly(2027, 1, 24));
        PayDue(loan);
        Run(loan, 7);
        var quote = loan.QuoteEarlyRepayment(400_000, mode);
        Assert.Equal(400_000, quote.Interest + quote.Principal);
        Assert.True(quote.Saving > 0);
        if (mode == EarlyRepaymentMode.ShorterTerm) Assert.True(quote.NewLastPayment < quote.OldLastPayment && quote.NewPayment == quote.OldPayment);
        else Assert.True(quote.NewLastPayment == quote.OldLastPayment && quote.NewPayment < quote.OldPayment);
        loan.RepayEarly(400_000, mode, quote.Total, Client, Now);
        Consistent(loan);
        Assert.Equal((quote.NewLastPayment, 2), (loan.CurrentSchedule.Last().DueOn, loan.ScheduleVersion));
        Assert.Equal(24, loan.Schedule.Count(i => i.ScheduleVersion == 1)); // прежняя версия сохранена
        // Дальше кредит живёт по новому графику до конца
        while (loan.Status != LoanStatus.Closed)
        {
            RunTo(loan, loan.NextPayment!.DueOn);
            PayDue(loan);
        }
        Assert.Equal(quote.NewLastPayment, loan.ClosedOn);
        Consistent(loan);
    }

    [Fact]
    public void J3_R9_stale_quote_overdue_and_too_small_amounts_are_refused()
    {
        var loan = Open();
        Run(loan, 10);
        var quote = loan.QuoteEarlyRepayment(null, EarlyRepaymentMode.ShorterTerm);
        Run(loan, 1);
        Assert.Throws<DomainException>(() => loan.RepayEarly(null, EarlyRepaymentMode.ShorterTerm, quote.Total, Client, Now));
        Assert.Throws<DomainException>(() => loan.QuoteEarlyRepayment(loan.AccruedToday, EarlyRepaymentMode.ShorterTerm));
        Run(loan, 30);
        Assert.Contains("наступивший", loan.EarlyRepaymentProblem);
    }

    [Fact]
    public void J3_R9_advance_is_used_first_in_full_repayment()
    {
        var loan = Open();
        loan.Pay(100_000, Client, Now);
        Run(loan, 5);
        var quote = loan.QuoteEarlyRepayment(null, EarlyRepaymentMode.ShorterTerm);
        Assert.Equal(100_000, quote.FromAdvance);
        loan.RepayEarly(null, EarlyRepaymentMode.ShorterTerm, quote.Total, Client, Now);
        Assert.Equal(LoanStatus.Closed, loan.Status);
        Consistent(loan);
    }

    // ---------- Новый график ----------

    private static void Approve(Loan loan, int grace, int extend)
    {
        var request = loan.RequestRestructuring(grace, extend, "Спад продаж", Client, Now);
        loan.ApproveRestructuring(request.Id, "Аналитик", "analyst", null, 1.4, false, Now);
    }

    [Fact]
    public void J3_R10_grace_and_extension_rebuild_the_schedule_from_overdue()
    {
        var loan = Open(months: 12);
        RunTo(loan, new DateOnly(2027, 1, 10)); // первый платёж пропущен
        Assert.Equal(LoanStatus.Overdue, loan.Status);
        var (principal, interestDue, penalty) = (loan.PrincipalOutstanding, loan.InterestDue, loan.PenaltyDue);
        Approve(loan, 2, 6);
        Assert.Equal((LoanStatus.Restructured, 0), (loan.Status, loan.DaysPastDue));
        Assert.Equal((principal, interestDue, penalty), (loan.PrincipalOutstanding, loan.InterestDue, loan.PenaltyDue));
        var future = loan.CurrentSchedule.Where(i => !i.IsPaid).ToList();
        Assert.All(future.Take(2), i => Assert.Equal(0, i.Principal));
        Assert.Equal((principal, interestDue), (future.Sum(i => i.Principal), future[0].AccruedInterest));
        Assert.Equal(new DateOnly(2028, 5, 24), future[^1].DueOn);
        Consistent(loan);
        while (loan.Status != LoanStatus.Closed)
        {
            RunTo(loan, loan.NextPayment!.DueOn);
            PayDue(loan);
            Consistent(loan);
        }
    }

    [Fact]
    public void J3_R10_after_a_new_overdue_the_loan_returns_to_restructured()
    {
        var loan = Open(months: 12);
        Run(loan, 5);
        Approve(loan, 1, 0);
        RunTo(loan, new DateOnly(2026, 12, 30));
        Assert.Equal(LoanStatus.Overdue, loan.Status);
        PayDue(loan);
        Assert.Equal(LoanStatus.Restructured, loan.Status);
    }

    [Fact]
    public void J3_R10_rules_one_request_limits_dscr_and_two_signatures()
    {
        var loan = Open(60_000_000, 0.2m, 36, ProductCode.Secured);
        Assert.Throws<DomainException>(() => loan.RequestRestructuring(7, 0, "x", Client, Now));
        Assert.Throws<DomainException>(() => loan.RequestRestructuring(0, 0, "x", Client, Now));
        Assert.Throws<DomainException>(() => loan.RequestRestructuring(0, 85, "x", Client, Now)); // 120 − 36 = 84
        Assert.Throws<DomainException>(() => loan.RequestRestructuring(1, 0, " ", Client, Now));
        var request = loan.RequestRestructuring(3, 12, "Спад", Client, Now);
        Assert.Throws<DomainException>(() => loan.RequestRestructuring(1, 0, "ещё", Client, Now));
        Assert.Throws<DomainException>(() => loan.ApproveRestructuring(request.Id, "А", "a", null, 0.9, true, Now));
        loan.ApproveRestructuring(request.Id, "А", "a", null, 1.3, true, Now);
        Assert.Equal((RestructuringStatus.AwaitingSecond, 1), (request.Status, loan.ScheduleVersion));
        Assert.Throws<DomainException>(() => loan.ApproveRestructuring(request.Id, "А", "a", null, 1.3, true, Now));
        loan.ApproveRestructuring(request.Id, "Б", "b", "ок", 1.3, true, Now);
        Assert.Equal((RestructuringStatus.Approved, 2, 48), (request.Status, loan.ScheduleVersion, loan.TermMonths));
        Assert.Throws<DomainException>(() => loan.DeclineRestructuring(request.Id, "Б", "поздно", Now));
        Consistent(loan);
    }

    [Fact]
    public void J3_R10_decline_needs_a_reason_and_changes_nothing()
    {
        var loan = Open();
        var request = loan.RequestRestructuring(1, 0, "Спад", Client, Now);
        Assert.Throws<DomainException>(() => loan.DeclineRestructuring(request.Id, "А", null, Now));
        loan.DeclineRestructuring(request.Id, "А", "Обороты растут", Now);
        Assert.Equal((RestructuringStatus.Declined, 1, LoanStatus.Active), (request.Status, loan.ScheduleVersion, loan.Status));
    }

    // ---------- Овердрафт ----------

    [Fact]
    public void J3_R11_overdraft_charges_only_days_of_use_and_only_the_drawn_part()
    {
        var loan = Overdraft();
        loan.Draw(200_000, Client, Now, "d1");
        loan.Draw(200_000, Client, Now, "d1"); // двойное нажатие
        Assert.Equal((200_000m, 300_000m), (loan.PrincipalOutstanding, loan.AvailableLimit));
        Run(loan, 10);
        var daily = Math.Round(200_000m * 0.25m / 365, 2, MidpointRounding.AwayFromZero);
        Assert.Equal(daily * 10, loan.InterestDue);
        loan.Pay(200_000 + daily * 10, Client, Now);
        Assert.Equal((0m, 0m, 500_000m), (loan.PrincipalOutstanding, loan.InterestDue, loan.AvailableLimit));
        Run(loan, 10);
        Assert.Equal(0, loan.InterestDue);
        Consistent(loan);
        Assert.Throws<DomainException>(() => loan.Draw(500_001, Client, Now));
    }

    [Fact]
    public void J3_R11_more_than_sixty_days_in_a_row_is_overdue_and_repayment_restores()
    {
        var loan = Overdraft();
        loan.Draw(100_000, Client, Now);
        for (var i = 0; i < LendingPolicy.OverdraftMaxDays; i++)
        {
            Run(loan, 1);
            if (loan.CurrentSchedule.Any(s => s.DueOn == loan.BusinessDate)) loan.Pay(loan.CurrentSchedule.Single(s => s.DueOn == loan.BusinessDate).Left, Client, Now);
        }
        Assert.Equal((0, LoanStatus.Active), (loan.DaysPastDue, loan.Status));
        Run(loan, 2);
        Assert.Equal(LoanStatus.Overdue, loan.Status);
        Assert.NotNull(loan.DrawProblem);
        // Потолок овердрафта — занятое, наступившее и пени: будущую плату за лимит заранее не берём
        loan.Pay(loan.MaxPayment, Client, Now);
        Assert.Equal((LoanStatus.Active, (DateOnly?)null), (loan.Status, loan.DrawnSince));
        Consistent(loan);
    }

    [Fact]
    public void Overdraft_without_debt_takes_no_payment()
    {
        var loan = Overdraft();
        Assert.Equal(0m, loan.MaxPayment);
        Assert.Equal("NOTHING_DUE", ActionCatalog.For(loan, ActorRole.Client).Single(a => a.Code == LoanAction.Pay).ReasonCode);
        loan.Draw(100_000, Client, Now);
        Run(loan, 3);
        Assert.Equal(loan.OverdraftDebt, loan.MaxPayment);
        loan.Pay(loan.MaxPayment, Client, Now);
        // Долг погашен — платить нечего, лишнее авансом не принимаем
        Assert.Equal((0m, 0m, 0m), (loan.OverdraftDebt, loan.MaxPayment, loan.AdvanceBalance));
        Assert.False(ActionCatalog.For(loan, ActorRole.Client).Single(a => a.Code == LoanAction.Pay).Allowed);
        Assert.Throws<DomainException>(() => loan.Pay(1m, Client, Now));
        Consistent(loan);
    }

    [Fact]
    public void Close_if_paid_ahead_does_nothing_while_debt_is_left()
    {
        var loan = Open();
        Run(loan, 10);
        loan.Pay(500_000m, Client, Now);
        Assert.False(loan.CloseIfPaidAhead(LoanActor.System, Now));
        Assert.Equal(LoanStatus.Active, loan.Status);
    }

    [Fact]
    public void J3_R11_limit_ends_closes_when_repaid_and_can_be_extended()
    {
        var closed = Overdraft();
        while (closed.BusinessDate < closed.TermEnd)
        {
            Run(closed, 1);
            PayDue(closed);
        }
        Assert.Equal(LoanStatus.Closed, closed.Status);

        var extended = Overdraft();
        var request = extended.RequestRestructuring(0, 12, "Нужен ещё год", Client, Now);
        extended.ApproveRestructuring(request.Id, "А", "a", null, 1.5, false, Now);
        Assert.Equal((24, 24, LoanStatus.Active), (extended.TermMonths, extended.CurrentSchedule.Count(), extended.Status));
        Assert.Throws<DomainException>(() => extended.PreviewRestructuring(1, 12));
    }

    // ---------- Сторно ----------

    [Fact]
    public void J3_R12_reversal_restores_balances_with_a_link_and_only_once()
    {
        var loan = Open();
        RunTo(loan, new DateOnly(2027, 1, 24));
        var before = (loan.PrincipalOutstanding, loan.InterestDue, loan.PenaltyDue, loan.DaysPastDue);
        var payment = loan.Pay(loan.DueNow, Client, Now);
        var reversal = loan.Reverse(payment.Id, "Не тот счёт", Analyst, Now);
        Assert.Equal(before, (loan.PrincipalOutstanding, loan.InterestDue, loan.PenaltyDue, loan.DaysPastDue));
        Assert.Equal((payment.Id, "Не тот счёт", ActorRole.Underwriter), (reversal.ReversalOf, reversal.Note, reversal.Role));
        Assert.Throws<DomainException>(() => loan.Reverse(payment.Id, "ещё раз", Analyst, Now));
        Assert.Throws<DomainException>(() => loan.Reverse(loan.Operations[0].Id, "выдача", Analyst, Now));
        Assert.Throws<DomainException>(() => loan.Reverse(payment.Id, "", Analyst, Now));
        Consistent(loan);
    }

    [Fact]
    public void J3_R12_payment_cannot_be_reversed_after_the_schedule_changed()
    {
        var loan = Open();
        RunTo(loan, new DateOnly(2026, 12, 24));
        var payment = loan.Pay(loan.DueNow, Client, Now);
        Approve(loan, 1, 0);
        Assert.Contains("график", loan.ReversalProblem(payment));
    }

    // ---------- Сигналы ----------

    private static SignalCode[] Codes(Loan loan, SignalInputs data) => LoanSignalRules.Evaluate(loan, data).Select(f => f.Code).ToArray();

    [Fact]
    public void J3_R13_income_and_turnover_signals_have_exact_boundaries()
    {
        var loan = Open();
        Assert.Empty(Codes(loan, new SignalInputs(0.75m, 0.70m, 0)));
        Assert.Equal([SignalCode.IncomeDrop, SignalCode.CovenantTurnover], Codes(loan, new SignalInputs(0.74m, 0.69m, 100)));
        Assert.Empty(Codes(loan, new SignalInputs())); // счёт в другом банке — банк этого не видит
    }

    [Fact]
    public void J3_R13_short_for_payment_appears_before_the_due_date_and_resolves_itself()
    {
        var loan = Open();
        Run(loan, 5);
        Assert.True(loan.SyncSignals(LoanSignalRules.Evaluate(loan, new SignalInputs(1, 1, -50_000)), Now));
        var signal = Assert.Single(loan.OpenSignals);
        Assert.True(signal.RaisedOn < loan.NextPayment!.DueOn && signal.Level == SignalLevel.Red);
        Assert.Single(loan.TakeRaisedSignals());
        // Повтор не дублирует и второй раз не уведомляет
        Assert.False(loan.SyncSignals(LoanSignalRules.Evaluate(loan, new SignalInputs(1, 1, -50_000)), Now));
        Assert.Empty(loan.TakeRaisedSignals());
        Assert.True(loan.SyncSignals([], Now));
        Assert.NotNull(signal.ResolvedAt);
    }

    [Fact]
    public void J3_R13_partial_payment_and_repeated_delay()
    {
        var loan = Open();
        RunTo(loan, new DateOnly(2026, 12, 26));
        loan.Pay(10_000, Client, Now);
        Assert.Contains(SignalCode.PartialPayment, Codes(loan, new SignalInputs()));
        PayDue(loan);
        Assert.Empty(Codes(loan, new SignalInputs()));
        RunTo(loan, new DateOnly(2027, 1, 26));
        Assert.Contains(SignalCode.RepeatedDelay, Codes(loan, new SignalInputs()));
        PayDue(loan);
        Assert.Contains(SignalCode.RepeatedDelay, Codes(loan, new SignalInputs())); // две задержки за полгода — сигнал остаётся
    }

    // ---------- Корзины, действия, свойства ----------

    [Fact]
    public void J3_R19_bucket_moves_are_recorded_both_ways()
    {
        var loan = Open();
        RunTo(loan, new DateOnly(2027, 1, 30));
        PayDue(loan);
        Assert.Equal([(DelayBucket.None, DelayBucket.UpTo30), (DelayBucket.UpTo30, DelayBucket.UpTo60), (DelayBucket.UpTo60, DelayBucket.None)], loan.BucketMoves.Select(m => (m.From, m.To)));
    }

    [Fact]
    public void F3_actions_carry_a_reason_and_never_include_foreign_ones()
    {
        var loan = Open();
        var client = ActionCatalog.For(loan, ActorRole.Client, timeTravel: true);
        Assert.DoesNotContain(client, a => a.Code is LoanAction.Advance or LoanAction.Reverse or LoanAction.DecideRestructuring or LoanAction.Draw);
        Assert.All(client, a => Assert.True(a.Allowed));
        Run(loan, 40);
        var early = ActionCatalog.For(loan, ActorRole.Client).Single(a => a.Code == LoanAction.EarlyRepay);
        Assert.False(early.Allowed);
        Assert.False(string.IsNullOrWhiteSpace(early.Reason));
        Assert.Empty(ActionCatalog.For(loan, ActorRole.Agent, timeTravel: true));
    }

    /// <summary>1 000 случайных кредитов: платежи, пропуски, досрочное, новый график, сторно — остатки всегда сходятся, выданное возвращается целиком.</summary>
    [Fact]
    public void J3_properties_hold_for_a_thousand_random_stories()
    {
        var random = new Random(20261125);
        for (var n = 0; n < 1_000; n++)
        {
            var months = random.Next(6, 25);
            var loan = Open(random.Next(300, 5_000) * 1_000m, random.Next(15, 35) / 100m, months);
            for (var step = 0; step < 12 && loan.Status is not (LoanStatus.Closed or LoanStatus.Default); step++)
            {
                Run(loan, random.Next(1, 25));
                if (loan.Status is LoanStatus.Closed or LoanStatus.Default) break;
                switch (random.Next(5))
                {
                    case 0:
                    case 1:
                        PayDue(loan);
                        break;
                    case 2 when loan.EarlyRepaymentProblem is null:
                        var mode = (EarlyRepaymentMode)random.Next(2);
                        decimal? amount = random.Next(4) == 0 ? null : Math.Round(loan.AccruedToday + loan.PrincipalOutstanding * random.Next(5, 60) / 100m, 2);
                        var quote = loan.QuoteEarlyRepayment(amount, mode);
                        loan.RepayEarly(amount, mode, quote.Total, Client, Now);
                        break;
                    case 3 when loan.RestructuringProblem is null && loan.CurrentSchedule.Count(i => !i.IsDue(loan.BusinessDate)) > 3:
                        Approve(loan, random.Next(1, 3), 0);
                        break;
                    case 4 when loan.Operations.LastOrDefault(o => loan.ReversalProblem(o) is null) is { } payment:
                        loan.Reverse(payment.Id, "ошибка", Analyst, Now);
                        break;
                }
                Consistent(loan);
            }
            while (loan.Status != LoanStatus.Closed)
            {
                if (loan.NextPayment is { } next) RunTo(loan, next.DueOn);
                PayDue(loan);
            }
            Consistent(loan);
            var returned = loan.Operations.Where(o => o.Kind is LoanOperationKind.Payment or LoanOperationKind.AdvanceApplied or LoanOperationKind.EarlyRepayment).Sum(o => o.Principal)
                           - loan.Operations.Where(o => o.Kind == LoanOperationKind.Reversal).Sum(o => o.Principal);
            Assert.Equal(loan.ApprovedAmount, returned);
        }
    }
}
