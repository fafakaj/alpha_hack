namespace AlfaVovremya.Domain.Borrowers;

/// <summary>Операция из выписки: Inflow — поступление на счёт клиента, иначе списание. CounterpartyAccount — счёт контрагента (есть в 1С).</summary>
public sealed record StatementOperation(DateOnly Date, decimal Amount, bool Inflow, string CounterpartyInn, string Counterparty, string Purpose, string CounterpartyAccount = "")
{
    private static readonly string[] LoanMarkers = ["кредит", "займ", "процент"];
    private static readonly string[] BorrowedMarkers = ["кредит", "займ"];

    /// <summary>Балансовые счета ссудной задолженности (452 — кредиты юрлицам, 455 — физлицам): с них выдают кредит.</summary>
    private static readonly string[] LoanAccounts = ["452", "455"];

    /// <summary>
    /// Платёж по кредиту: у банка он уже есть в бюро, в DSCR учитывается в знаменателе — поэтому в поток выписки он возвращается.
    /// Лизинг не возвращается: лизинговой компании может не быть в БКИ, и тогда долг пропал бы из расчёта; он остаётся расходом.
    /// </summary>
    public bool IsDebtService => !Inflow && LoanMarkers.Any(m => Purpose.Contains(m, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Поступление — выручка, а не перевод со своего же счёта (тот же ИНН) и не выдача кредита или займа
    /// (назначение «кредит»/«займ» или ссудный счёт 452/455): иначе выписку легко «накачать» чужими деньгами.
    /// </summary>
    public bool IsRevenue(string ownerInn) =>
        Inflow
        && CounterpartyInn != ownerInn
        && !BorrowedMarkers.Any(m => Purpose.Contains(m, StringComparison.OrdinalIgnoreCase))
        && !LoanAccounts.Any(a => CounterpartyAccount.StartsWith(a, StringComparison.Ordinal));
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
/// TotalInflow — только выручка; переводы со своих счетов и выдачи кредитов — в NonRevenueInflow (остатки сверяются по всем).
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
    string Sha256,
    decimal NonRevenueInflow = 0,
    bool HasDeclaredPeriod = false)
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
