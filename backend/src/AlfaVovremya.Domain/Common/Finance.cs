namespace AlfaVovremya.Domain.Common;

/// <summary>Финансовые формулы. Считаем в double, наружу отдаём decimal, округлённый до копеек.</summary>
public static class Finance
{
    /// <summary>Аннуитетный платёж в месяц.</summary>
    public static decimal AnnuityPayment(decimal amount, decimal annualRate, int months)
    {
        if (months <= 0) throw new DomainException("Срок должен быть положительным");
        var r = (double)annualRate / 12;
        var payment = r == 0 ? (double)amount / months : (double)amount * r / (1 - Math.Pow(1 + r, -months));
        return Math.Round((decimal)payment, 2);
    }

    /// <summary>Какую сумму можно взять, если платить не больше <paramref name="payment"/> в месяц.</summary>
    public static decimal PrincipalForPayment(decimal payment, decimal annualRate, int months)
    {
        var r = (double)annualRate / 12;
        var principal = r == 0 ? (double)payment * months : (double)payment * (1 - Math.Pow(1 + r, -months)) / r;
        return Math.Round((decimal)principal, 2);
    }

    public static int MonthsBetween(DateOnly from, DateOnly to) =>
        (to.Year - from.Year) * 12 + (to.Month - from.Month) - (to.Day < from.Day ? 1 : 0);
}
