namespace AlfaVovremya.Domain.Borrowers;

// Данные о заёмщике из внешних источников. Неизменяемые: что пришло — то и сохраняем снимком.

public enum Industry
{
    Horeca,
    Logistics,
    Construction,
    Retail,
    Manufacturing,
}

public enum RegistryStatus
{
    Active,
    Liquidating,
}

/// <summary>ЕГРЮЛ/ЕГРИП.</summary>
public sealed record CompanyRegistration(
    string Inn,
    string Ogrn,
    string Name,
    string Form,
    string Okved,
    Industry Industry,
    string Region,
    DateOnly RegisteredAt,
    string Director,
    int Employees,
    RegistryStatus Status);

/// <summary>
/// «Прозрачный бизнес» ФНС, ЕФРСБ, сервис ФНС о приостановке операций по счетам, ФССП (research/01 §A).
/// В моке приходят одним ответом; в целевом решении — отдельные адаптеры.
/// </summary>
public sealed record RiskFlags(bool MassAddress, bool TaxDebt, bool Bankrupt = false, bool AccountsSuspended = false, decimal EnforcementDebt = 0);

/// <summary>ГИР БО — годовая бухотчётность.</summary>
public sealed record FinancialStatements(decimal RevenueLastYear, decimal RevenuePrevYear);

public sealed record BureauLoan(string Creditor, decimal Balance, decimal MonthlyPayment);

/// <summary>Отчёт бюро кредитных историй. HasHistory — были ли кредиты вообще (в том числе закрытые).</summary>
public sealed record BureauReport(IReadOnlyList<BureauLoan> Loans, bool OverdueNow, int Overdue30Last12m, int Inquiries30d, bool? HasHistory = null)
{
    /// <summary>Есть кредитная история: бюро так ответило, или видны кредиты и просрочки.</summary>
    public bool HasCreditHistory => HasHistory ?? (Loans.Count > 0 || Overdue30Last12m > 0);

    public decimal MonthlyPayments => Loans.Sum(l => l.MonthlyPayment);
    public decimal TotalDebt => Loans.Sum(l => l.Balance);
}

public sealed record RecurringPayment(string Name, decimal Amount, int DayOfMonth, IReadOnlyList<int>? Months = null)
{
    /// <summary>Months — номера месяцев 0..11 (как в JS), если платёж не ежемесячный.</summary>
    public bool DueOn(DateOnly date) => date.Day == DayOfMonth && (Months is null || Months.Contains(date.Month - 1));
}

/// <summary>Единый реестр субъектов МСП (ФНС): Included — компания в реестре, Category — микро / малое / среднее.</summary>
public sealed record SmeRegistryEntry(bool Included, string Category);

/// <summary>Откуда профиль потока: счёт в нашем банке (РКО) или разобранная выписка из другого банка.</summary>
public enum AccountDataSource
{
    Rko,
    Statement,
}

/// <summary>
/// Профиль денежного потока по расчётному счёту. HasStatements — банк видит обороты клиента (РКО или разобранная выписка).
/// StatementMonths — сколько месяцев покрывает выписка (для РКО — 0, история полная).
/// </summary>
public sealed record AccountProfile(
    decimal BalanceToday,
    decimal AvgDailyIncome,
    IReadOnlyList<decimal> Seasonality,
    IReadOnlyList<RecurringPayment> Recurring,
    decimal Noise,
    bool HasStatements,
    AccountDataSource Source = AccountDataSource.Rko,
    int StatementMonths = 0);

/// <summary>Всё, что конвейер собрал о заёмщике на этапе обогащения.</summary>
public sealed record EnrichmentSnapshot(
    CompanyRegistration Registration,
    RiskFlags Flags,
    FinancialStatements Statements,
    BureauReport Bureau,
    AccountProfile Account,
    DateTimeOffset CollectedAt,
    SmeRegistryEntry? Sme = null);

/// <summary>
/// Ответы источников, полученные до сбоя: при повторе обогащения конвейер запрашивает только недостающие.
/// Особенно важно для БКИ: каждый полный запрос остаётся в кредитной истории клиента.
/// </summary>
public sealed record EnrichmentParts(
    CompanyRegistration? Registration = null,
    RiskFlags? Flags = null,
    FinancialStatements? Statements = null,
    BureauReport? Bureau = null,
    AccountProfile? Account = null,
    SmeRegistryEntry? Sme = null)
{
    public IReadOnlyList<string> Obtained =>
        new (object? Part, string Name)[] { (Registration, "ЕГРЮЛ"), (Flags, "ФНС"), (Statements, "ГИР БО"), (Bureau, "БКИ"), (Account, "РКО"), (Sme, "реестр МСП") }
            .Where(p => p.Part is not null).Select(p => p.Name).ToList();
}
