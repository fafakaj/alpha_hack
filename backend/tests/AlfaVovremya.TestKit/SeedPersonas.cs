using System.Text.Json;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.TestKit;

/// <summary>Читает seed/personas.json — тот же набор синтетических компаний, что у фронта и mock-external.</summary>
public static class SeedPersonas
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Lazy<IReadOnlyList<Persona>> Cache = new(Load);

    public static IReadOnlyList<Persona> All => Cache.Value;

    public static Persona Get(string id) => All.Single(p => p.Id == id);

    /// <summary>Залог завода, как в демо-сидере: цех с землёй за 95 млн ₽ (по LTV 70% — до 66,5 млн).</summary>
    public static readonly Pledge FactoryPledge = new(CollateralType.RealEstate, 95_000_000m);

    private static IReadOnlyList<Persona> Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "seed", "personas.json");
        var raw = JsonSerializer.Deserialize<List<PersonaJson>>(File.ReadAllText(path), Json)!;
        return raw.Select(ToPersona).ToList();
    }

    private static Persona ToPersona(PersonaJson p) => new(
        p.Id,
        p.User.Name,
        new CompanyRegistration(
            p.Company.Inn, p.Company.Ogrn, p.Company.Name, p.Company.Form, p.Company.Okved,
            Enum.Parse<Industry>(p.Company.Industry, ignoreCase: true), p.Company.Region,
            DateOnly.Parse(p.Company.RegisteredAt), p.Company.Director, p.Company.Employees,
            p.Flags.Status == "ACTIVE" ? RegistryStatus.Active : RegistryStatus.Liquidating, p.ShortName),
        new RiskFlags(p.Flags.MassAddress, p.Flags.TaxDebt, p.Flags.Bankrupt, p.Flags.AccountsSuspended, p.Flags.EnforcementDebt),
        new FinancialStatements(p.Company.RevenueLastYear, p.Company.RevenuePrevYear, p.Company.VatPayer),
        new BureauReport(p.Bureau.Loans.Select(l => new BureauLoan(l.Bank, l.Balance, l.MonthlyPayment, l.FloatingRate)).ToList(), p.Bureau.OverdueNow, p.Bureau.Overdue30Last12m, p.Bureau.Inquiries30d),
        new AccountProfile(
            p.Cash.BalanceToday, p.Cash.AvgDailyIncome, p.Cash.Seasonality,
            p.Cash.Recurring.Select(r => new RecurringPayment(r.Name, r.Amount, r.DayOfMonth, r.Months)).ToList(),
            p.Cash.Noise, p.HasStatements));

    private sealed record PersonaJson(string Id, string ShortName, UserJson User, CompanyJson Company, BureauJson Bureau, FlagsJson Flags, CashJson Cash, bool HasStatements);
    private sealed record UserJson(string Name, string Role);
    private sealed record CompanyJson(string Inn, string Ogrn, string Name, string Form, string Okved, string Industry, string Region, string RegisteredAt, string Director, decimal RevenueLastYear, decimal RevenuePrevYear, int Employees, bool VatPayer = false);
    private sealed record BureauJson(List<LoanJson> Loans, bool OverdueNow, int Overdue30Last12m, int Inquiries30d);
    private sealed record LoanJson(string Bank, decimal Balance, decimal MonthlyPayment, bool FloatingRate = false);
    private sealed record FlagsJson(string Status, bool MassAddress, bool TaxDebt, bool Bankrupt = false, bool AccountsSuspended = false, decimal EnforcementDebt = 0);
    private sealed record CashJson(decimal BalanceToday, decimal AvgDailyIncome, List<decimal> Seasonality, List<RecurringJson> Recurring, decimal Noise);
    private sealed record RecurringJson(string Name, decimal Amount, int DayOfMonth, List<int>? Months);
}

public sealed record Persona(
    string Id,
    string UserName,
    CompanyRegistration Registration,
    RiskFlags Flags,
    FinancialStatements Statements,
    BureauReport Bureau,
    AccountProfile Account)
{
    public string Inn => Registration.Inn;

    public EnrichmentSnapshot Snapshot(DateTimeOffset at) => new(Registration, Flags, Statements, Bureau, Account, at);
}
