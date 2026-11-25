using AlfaVovremya.Domain.Applications;

namespace AlfaVovremya.Domain.Lending;

/// <summary>Как клиент ведёт себя, пока на демо идёт время: платит всё, не платит, платит половину наступившего платежа.</summary>
public enum PaymentBehaviour
{
    Pay,
    Miss,
    Partial,
}

/// <summary>Имитация времени (F2): двигает только дату кредита, по одному дню и теми же методами, что настоящая обработка.</summary>
public static class LoanSimulation
{
    public const int MaxDays = 731;

    /// <summary>В журнале видно, что платёж сделала имитация, а не клиент.</summary>
    public static readonly LoanActor Actor = new("Имитация платежа клиента", ActorRole.System);

    /// <summary>Дата через столько-то месяцев. С даты платежа попадает на дату платежа: 28 февраля у кредита от 31-го → 31 марта.</summary>
    public static DateOnly AfterMonths(Loan loan, int months)
    {
        var passed = (loan.BusinessDate.Year - loan.OpenedOn.Year) * 12 + loan.BusinessDate.Month - loan.OpenedOn.Month;
        return loan.OpenedOn.AddMonths(passed) == loan.BusinessDate
            ? loan.OpenedOn.AddMonths(passed + months)
            : loan.BusinessDate.AddMonths(months);
    }

    /// <summary>Довести кредит до даты. Повтор ничего не меняет: прошедшие дни пропускаются, платёж дня — с ключом дня.</summary>
    public static void Run(Loan loan, DateOnly until, PaymentBehaviour behaviour, DateTimeOffset now)
    {
        for (var day = loan.BusinessDate.AddDays(1); day <= until && loan.ProcessDay(day, now); day = day.AddDays(1))
        {
            var amount = behaviour switch
            {
                // Овердрафт гасится с поступлений: в имитации — доля лимита в день
                PaymentBehaviour.Pay => loan.DueNow + Math.Min(loan.OverdraftDebt - (loan.OverdraftOverdueSince is null ? 0 : loan.OverdraftDebt), LendingPolicy.Round(loan.ApprovedAmount * LendingPolicy.OverdraftDailyRepayment)),
                PaymentBehaviour.Partial => LendingPolicy.Round(loan.CurrentSchedule.Where(i => i.DueOn == day).Sum(i => i.Left) / 2),
                _ => 0,
            };
            if (amount > 0 && loan.Status != LoanStatus.Closed) loan.Pay(amount, Actor, now, $"day:{day:yyyy-MM-dd}");
        }
    }
}
