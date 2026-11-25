using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Lending;

namespace AlfaVovremya.Application.Lending;

/// <summary>Кредит глазами прогноза остатка.</summary>
public static class LoanCashflow
{
    /// <summary>
    /// Имитация на демо уводит дату кредита вперёд, а прогноз начинается сегодня. Тогда «сегодня» кредита — его дата, и события сдвигаются
    /// на ту же разницу: через месяц по кредиту — через месяц и в прогнозе.
    /// </summary>
    public static LoanFlow Of(Loan loan, DateOnly today)
    {
        var loanToday = loan.BusinessDate > today ? loan.BusinessDate : today;
        var shift = loanToday.DayNumber - today.DayNumber;
        DateOnly At(DateOnly day) => day.AddDays(-shift);

        var number = "К-" + loan.Number;
        var revolving = loan.IsRevolving;
        var paymentName = revolving ? $"Плата за лимит {number}" : $"Платёж по кредиту {number}";
        var cash = new List<LoanCash>();
        foreach (var o in loan.Operations)
        {
            if (o.Kind == LoanOperationKind.Reversal) cash.Add(new(At(o.BusinessDate), o.Amount, $"Возврат платежа {number}"));
            if (o is { Kind: LoanOperationKind.Disbursement or LoanOperationKind.Draw, Amount: > 0 }) cash.Add(new(At(o.BusinessDate), o.Amount, $"Выдача кредита {number}"));
            if (o.Kind is LoanOperationKind.Payment or LoanOperationKind.EarlyRepayment) cash.Add(new(At(o.BusinessDate), -o.Amount, paymentName));
        }
        if (loan.Status == LoanStatus.Closed) return new LoanFlow(cash);

        // Наступившее и не внесённое банк ждёт уже сейчас — в прогнозе это завтра
        var arrears = loan.CurrentSchedule.Where(i => i.IsDue(loanToday)).Sum(i => i.Left) + loan.PenaltyDue + (loan.OverdraftOverdueSince is null ? 0 : loan.OverdraftDebt);
        var advance = Math.Max(0, loan.AdvanceBalance - arrears);
        if (arrears > loan.AdvanceBalance)
            cash.Add(new(today.AddDays(1), loan.AdvanceBalance - arrears, loan.DaysPastDue > 0 ? $"Просрочка по кредиту {number}" : paymentName));
        foreach (var item in loan.CurrentSchedule.Where(i => !i.IsDue(loanToday) && !i.IsPaid))
        {
            var fromAdvance = Math.Min(advance, item.Left);
            advance -= fromAdvance;
            if (item.Left > fromAdvance) cash.Add(new(At(item.DueOn), fromAdvance - item.Left, paymentName));
        }
        return revolving ? new LoanFlow(cash, loan.AvailableLimit, loan.Rate) : new LoanFlow(cash);
    }
}
