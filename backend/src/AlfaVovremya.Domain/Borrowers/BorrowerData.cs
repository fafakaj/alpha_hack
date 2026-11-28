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
    RegistryStatus Status,
    string? ShortName = null,
    bool Synthetic = false);

/// <summary>
/// «Прозрачный бизнес» ФНС, ЕФРСБ, сервис ФНС о приостановке операций по счетам, ФССП (research/01 §A).
/// В моке приходят одним ответом; в целевом решении — отдельные адаптеры.
/// </summary>
public sealed record RiskFlags(bool MassAddress, bool TaxDebt, bool Bankrupt = false, bool AccountsSuspended = false, decimal EnforcementDebt = 0);

/// <summary>ГИР БО — годовая бухотчётность.</summary>
/// <param name="VatPayer">Плательщик НДС (ОСН): выручка в отчётности без НДС, поступления на счёт — с НДС. Не знаем — как на УСН (строже).</param>
public sealed record FinancialStatements(decimal RevenueLastYear, decimal RevenuePrevYear, bool VatPayer = false);

/// <summary>Действующий кредит из БКИ. FloatingRate — ставка привязана к ключевой: платёж вырастет вместе с ней.</summary>
public sealed record BureauLoan(string Creditor, decimal Balance, decimal MonthlyPayment, bool FloatingRate = false);

/// <summary>Отчёт бюро кредитных историй.</summary>
public sealed record BureauReport(IReadOnlyList<BureauLoan> Loans, bool OverdueNow, int Overdue30Last12m, int Inquiries30d)
{
    public decimal MonthlyPayments => Loans.Sum(l => l.MonthlyPayment);
    public decimal TotalDebt => Loans.Sum(l => l.Balance);

    /// <summary>Есть ли кредитная история. Мок БКИ отдаёт только действующие кредиты, поэтому история — это они или просрочки.</summary>
    public bool HasHistory => Loans.Count > 0 || Overdue30Last12m > 0;
}

public sealed record RecurringPayment(string Name, decimal Amount, int DayOfMonth, IReadOnlyList<int>? Months = null)
{
    /// <summary>Months — номера месяцев 0..11 (как в JS), если платёж не ежемесячный.</summary>
    public bool DueOn(DateOnly date) => date.Day == DayOfMonth && (Months is null || Months.Contains(date.Month - 1));

    /// <summary>Название внутри фразы: «аренда», но «УСН за квартал» — аббревиатура остаётся заглавной.</summary>
    public string NameInSentence() =>
        Name.Length > 1 && char.IsUpper(Name[1]) ? Name : Name.Length > 0 ? char.ToLowerInvariant(Name[0]) + Name[1..] : Name;
}

/// <summary>
/// Профиль денежного потока по расчётному счёту (РКО). У профиля из выписки другого банка MonthlyCfads — поток
/// по выписке (платежи по кредитам — те, что в выписке), ObservedMonths — фактические месяцы выписки (1..12).
/// </summary>
public sealed record AccountProfile(
    decimal BalanceToday,
    decimal AvgDailyIncome,
    IReadOnlyList<decimal> Seasonality,
    IReadOnlyList<RecurringPayment> Recurring,
    decimal Noise,
    bool HasStatements,
    decimal? MonthlyCfads = null,
    IReadOnlyList<int>? ObservedMonths = null,
    decimal RecentIncomeFactor = 1)
{
    // RecentIncomeFactor — поступления за последние 30 дней к обычным (1 — как всегда). Видит банк по своему счёту;
    // на демо меняет переключатель «поступления упали» в mock-external. Скоринг им не пользуется: месяц — не тренд

    /// <summary>Поступления за год по профилю: средний день × сезонность каждого месяца.</summary>
    public decimal AnnualIncome() => Math.Round(AvgDailyIncome * 30.4m * Seasonality.Sum(), 2);
}

/// <summary>Всё, что конвейер собрал о заёмщике на этапе обогащения.</summary>
public sealed record EnrichmentSnapshot(
    CompanyRegistration Registration,
    RiskFlags Flags,
    FinancialStatements Statements,
    BureauReport Bureau,
    AccountProfile Account,
    DateTimeOffset CollectedAt);

/// <summary>Имена источников обогащения — в журнале заявки, логах и сообщениях о недоступности.</summary>
public static class EnrichmentSources
{
    public const string Registry = "ЕГРЮЛ/ЕГРИП";
    public const string RiskFlags = "«Прозрачный бизнес»";
    public const string Statements = "ГИР БО";
    public const string Bureau = "БКИ";
    public const string Account = "РКО";

    /// <summary>
    /// Имя источника для клиента и аналитика: у ИП (ИНН из 12 цифр) реестр — ЕГРИП, а вместо бухотчётности ГИР БО —
    /// декларация в ФНС; у юрлица — ЕГРЮЛ и ГИР БО. Форму знаем по ИНН ещё до ответа реестра.
    /// </summary>
    public static string NameFor(string source, string inn)
    {
        var soleProprietor = inn.Length == 12;
        return source switch
        {
            Registry => soleProprietor ? "ЕГРИП" : "ЕГРЮЛ",
            Statements when soleProprietor => "ФНС: декларация ИП",
            _ => source,
        };
    }

    /// <summary>«ГИР БО не отвечает», «ЕГРИП, БКИ не отвечают» — с именами источников по форме клиента.</summary>
    public static string NotResponding(IReadOnlyList<string> sources, string inn) =>
        $"{string.Join(", ", sources.Select(s => NameFor(s, inn)))} {(sources.Count == 1 ? "не отвечает" : "не отвечают")}";
}

/// <summary>
/// Ответы источников, полученные к этому моменту. Повтор обогащения после сбоя запрашивает только недостающие:
/// успешный полный запрос в БКИ не повторяется (каждый такой запрос виден в кредитной истории клиента).
/// </summary>
public sealed record PartialSnapshot(
    CompanyRegistration? Registration = null,
    RiskFlags? Flags = null,
    FinancialStatements? Statements = null,
    BureauReport? Bureau = null,
    AccountProfile? Account = null)
{
    public static PartialSnapshot Empty { get; } = new();

    public bool IsComplete => Missing.Count == 0;

    /// <summary>Источники, от которых ответа ещё нет.</summary>
    public IReadOnlyList<string> Missing => new (object? Answer, string Source)[]
        {
            (Registration, EnrichmentSources.Registry),
            (Flags, EnrichmentSources.RiskFlags),
            (Statements, EnrichmentSources.Statements),
            (Bureau, EnrichmentSources.Bureau),
            (Account, EnrichmentSources.Account),
        }
        .Where(s => s.Answer is null)
        .Select(s => s.Source)
        .ToList();

    public EnrichmentSnapshot ToSnapshot(DateTimeOffset collectedAt) =>
        IsComplete
            ? new EnrichmentSnapshot(Registration!, Flags!, Statements!, Bureau!, Account!, collectedAt)
            : throw new InvalidOperationException($"Снимок неполный: нет ответа от {string.Join(", ", Missing)}");
}
