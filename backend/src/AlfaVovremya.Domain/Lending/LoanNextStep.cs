namespace AlfaVovremya.Domain.Lending;

/// <summary>Что по кредиту дальше: одна фраза для экрана и сумма, которую предлагаем внести.</summary>
public sealed record LoanNextStep(string Title, string Text, decimal? Amount = null, DateOnly? On = null)
{
    public static LoanNextStep For(Loan loan)
    {
        var what = loan.IsRevolving ? "Плата за лимит" : "Платёж";
        if (loan.Status == LoanStatus.Closed)
            return new("Кредит закрыт", $"Всё выплачено {loan.ClosedOn:dd.MM.yyyy}, платить больше нечего.");
        if (loan.Status == LoanStatus.Default)
            return new("Кредит в дефолте", $"Просрочка {loan.DaysPastDue} дн. Вернуться в график можно только полным погашением — начните с просроченной суммы и пеней.", loan.DueNow);
        if (loan.DaysPastDue > 0)
            return new($"Просрочка {loan.DaysPastDue} дн.", $"Внесите просроченную сумму: каждый день на неё начисляется {LendingPolicy.PenaltyRatePerDay * 100:0.##}% пеней, и новые кредиты банк не выдаёт.", loan.DueNow);
        if (loan.DueNow > 0)
            return loan.NextPayment is { } today && today.DueOn == loan.BusinessDate
                ? new("Сегодня день платежа", $"{what} по графику — {today.DueOn:dd.MM.yyyy}. Внесите сегодня, чтобы не было пеней.", loan.DueNow, today.DueOn)
                : new("Остались пени", "Платежи внесены, остались пени за прошлую просрочку.", loan.DueNow);
        if (loan.IsRevolving && loan.OverdraftDebt > 0)
            return new($"Занято {loan.PrincipalOutstanding:N2} ₽", $"Проценты за дни — {loan.InterestDue:N2} ₽. Погасите до {(loan.DrawnSince ?? loan.BusinessDate).AddDays(LendingPolicy.OverdraftMaxDays):dd.MM.yyyy}: дольше {LendingPolicy.OverdraftMaxDays} дней в минусе — просрочка.", loan.OverdraftDebt);
        return loan.NextPayment is { } next
            ? new($"{what} {next.DueOn:dd.MM.yyyy}", loan.AdvanceBalance > 0 ? $"Из аванса зачтётся {Math.Min(loan.AdvanceBalance, next.Left):N2} ₽."
                    : loan.IsRevolving ? "Долга нет. Плату за лимит внесёте в день платежа, заранее платить не нужно."
                    : "Можно внести заранее: сумма полежит авансом до даты платежа.",
                Math.Max(0, next.Left - loan.AdvanceBalance), next.DueOn)
            : new("Лимит действует", "Плата внесена до конца срока.");
    }
}

/// <summary>Корзины просрочки портфеля: границы последней — порог дефолта.</summary>
public enum DelayBucket
{
    None,
    UpTo30,
    UpTo60,
    BeforeDefault,
    Default,
}

public static class DelayBuckets
{
    public static DelayBucket Of(int daysPastDue) => daysPastDue switch
    {
        <= 0 => DelayBucket.None,
        <= 30 => DelayBucket.UpTo30,
        <= 60 => DelayBucket.UpTo60,
        < LendingPolicy.DefaultAfterDays => DelayBucket.BeforeDefault,
        _ => DelayBucket.Default,
    };


    public static string Title(DelayBucket bucket) => bucket switch
    {
        DelayBucket.None => "0",
        DelayBucket.UpTo30 => "1–30",
        DelayBucket.UpTo60 => "31–60",
        DelayBucket.BeforeDefault => $"61–{LendingPolicy.DefaultAfterDays - 1}",
        _ => $"{LendingPolicy.DefaultAfterDays}+",
    };
}
