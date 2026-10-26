namespace AlfaVovremya.Domain.Borrowers;

/// <summary>Операция из выписки: Inflow — поступление на счёт клиента, иначе списание.</summary>
public sealed record StatementOperation(DateOnly Date, decimal Amount, bool Inflow, string CounterpartyInn, string Counterparty, string Purpose)
{
    private static readonly string[] LoanMarkers = ["кредит", "займ", "процент", "лизинг"];

    /// <summary>Платёж по кредиту или лизингу: у банка он уже есть в бюро, в DSCR учитывается в знаменателе.</summary>
    public bool IsDebtService => !Inflow && LoanMarkers.Any(m => Purpose.Contains(m, StringComparison.OrdinalIgnoreCase));
}

public enum StatementFormat
{
    ClientBankExchange,
    Csv,
}

/// <summary>Регулярный расход, найденный в выписке: тот же получатель в большинстве месяцев.</summary>
public sealed record StatementOutflow(string Name, decimal MonthlyAmount, int DayOfMonth);

/// <summary>
/// Итоги разобранной выписки: период, обороты, помесячные поступления, регулярные расходы.
/// Хранится в заявке — по ней конвейер считает поток счёта и DSCR для клиента другого банка.
/// </summary>
public sealed record StatementSummary(
    StatementFormat Format,
    string Account,
    string OwnerInn,
    DateOnly From,
    DateOnly To,
    int Operations,
    decimal OpeningBalance,
    decimal ClosingBalance,
    decimal TotalInflow,
    decimal TotalOutflow,
    decimal DebtServiceOutflow,
    IReadOnlyList<decimal> MonthlyInflow,
    IReadOnlyList<StatementOutflow> Recurring,
    string Sha256)
{
    public const int MinDays = 90;

    public int Days => To.DayNumber - From.DayNumber + 1;
    public decimal Months => Days / 30.4m;
    public decimal AvgMonthlyInflow => Math.Round(TotalInflow / Months, 2);
    public decimal AvgMonthlyOutflow => Math.Round(TotalOutflow / Months, 2);

    /// <summary>Поток счёта в месяц за период выписки до платежей по долгу (платежи по кредитам — те, что найдены в выписке).</summary>
    public decimal MonthlyCfads => Math.Round((TotalInflow - TotalOutflow + DebtServiceOutflow) / Months, 2);

    /// <summary>Поступления за год: фактические месяцы выписки + месяцы вне неё по худшему месяцу выписки.</summary>
    public decimal AnnualInflow => Math.Round(AvgDaily * 30.4m * Seasonality().Sum(), 2);

    /// <summary>
    /// Поток в месяц в среднем за год: поток периода × (годовые поступления / поступления периода × 12), не больше потока периода.
    /// Выписка за сезон не растягивается на год; маржа считается той же, вне сезона меньше выручки — меньше и потока.
    /// </summary>
    public decimal AnnualMonthlyCfads => Math.Round(MonthlyCfads * Math.Min(1m, Seasonality().Average()), 2);

    private decimal AvgDaily => Days > 0 ? TotalInflow / Days : 0;

    /// <summary>
    /// Сезонность по выписке относительно среднего дня периода. Месяцы вне выписки — по худшему месяцу выписки:
    /// выписка могла попасть на сезон, и средний коэффициент растянул бы пик на весь год (консервативно).
    /// </summary>
    private decimal[] Seasonality()
    {
        var seasonality = Enumerable.Repeat(1m, 12).ToArray();
        if (AvgDaily <= 0 || MonthlyInflow.Count == 0) return seasonality;
        for (var i = 0; i < MonthlyInflow.Count; i++)
            seasonality[From.AddMonths(i).Month - 1] = Math.Round(MonthlyInflow[i] / (AvgDaily * 30.4m), 3);
        var worst = ObservedMonths().Select(m => seasonality[m - 1]).Min();
        for (var m = 1; m <= 12; m++)
            if (!ObservedMonths().Contains(m)) seasonality[m - 1] = worst;
        return seasonality;
    }

    /// <summary>Фактические месяцы выписки, 1..12.</summary>
    private IReadOnlyList<int> ObservedMonths() =>
        Enumerable.Range(0, MonthlyInflow.Count).Select(i => From.AddMonths(i).Month).Distinct().ToList();

    /// <summary>
    /// Профиль счёта для прогноза и скоринга: средний дневной приход, сезонность выписки, регулярные расходы
    /// по получателям; всё, что не повторяется, — одной строкой «прочие списания». Поток — по выписке за год.
    /// </summary>
    public AccountProfile ToAccountProfile()
    {
        var recurring = Recurring.Select(r => new RecurringPayment(r.Name, r.MonthlyAmount, r.DayOfMonth)).ToList();
        var other = Math.Round(TotalOutflow / Months - Recurring.Sum(r => r.MonthlyAmount), 2);
        if (other > 0) recurring.Add(new RecurringPayment("Прочие списания по выписке", other, 20));

        return new AccountProfile(ClosingBalance, Math.Round(AvgDaily, 2), Seasonality(), recurring, 0.1m, HasStatements: true,
            MonthlyCfads: AnnualMonthlyCfads, ObservedMonths: ObservedMonths());
    }
}
