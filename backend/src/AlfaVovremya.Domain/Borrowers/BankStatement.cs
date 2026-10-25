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

    /// <summary>Поток счёта в месяц до платежей по долгу — та же величина, что CFADS по счёту у клиента РКО.</summary>
    public decimal MonthlyCfads => Math.Round((TotalInflow - TotalOutflow + DebtServiceOutflow) / Months, 2);

    /// <summary>
    /// Профиль счёта для прогноза и скоринга: средний дневной приход, сезонность по фактическим месяцам выписки,
    /// регулярные расходы по получателям; всё, что не повторяется, — одной строкой «прочие списания».
    /// </summary>
    public AccountProfile ToAccountProfile()
    {
        var avgDaily = TotalInflow / Days;
        var seasonality = Enumerable.Repeat(1m, 12).ToArray();
        for (var i = 0; i < MonthlyInflow.Count; i++)
        {
            var month = From.AddMonths(i);
            if (avgDaily > 0) seasonality[month.Month - 1] = Math.Round(MonthlyInflow[i] / (avgDaily * 30.4m), 3);
        }
        // Месяцы вне выписки — средний коэффициент, чтобы прогноз не завышал и не занижал обороты
        var known = MonthlyInflow.Count == 0 ? 1m : seasonality.Where((_, m) => Covered(m)).DefaultIfEmpty(1m).Average();
        for (var m = 0; m < 12; m++)
            if (!Covered(m)) seasonality[m] = Math.Round(known, 3);

        var recurring = Recurring.Select(r => new RecurringPayment(r.Name, r.MonthlyAmount, r.DayOfMonth)).ToList();
        var other = Math.Round(TotalOutflow / Months - Recurring.Sum(r => r.MonthlyAmount), 2);
        if (other > 0) recurring.Add(new RecurringPayment("Прочие списания по выписке", other, 20));

        return new AccountProfile(ClosingBalance, Math.Round(avgDaily, 2), seasonality, recurring, 0.1m, HasStatements: true);
    }

    private bool Covered(int monthIndex) =>
        Enumerable.Range(0, MonthlyInflow.Count).Any(i => From.AddMonths(i).Month - 1 == monthIndex);
}
