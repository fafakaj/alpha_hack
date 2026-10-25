// Имитация внешних систем для автономной проверки: ЕГРЮЛ/ЕГРИП, «Прозрачный бизнес», ГИР БО, БКИ, РКО, реестр МСП.
// Контракты упрощены, но сохраняют смысл интеграций. Данные — seed/personas.json (синтетика); для любого другого
// ИНН с корректной контрольной суммой компания генерируется детерминированно (SyntheticCompanies).
// POST /admin/faults позволяет «уронить» источник, чтобы показать устойчивость конвейера.
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using AlfaVovremya.MockExternal;

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper));
});
builder.Services.AddSingleton(_ => PersonaStore.Load(builder.Configuration["Seed:Path"] ?? "seed/personas.json"));
builder.Services.AddSingleton<FaultRegistry>();
builder.Services.AddHealthChecks();

var app = builder.Build();

app.Use(async (context, next) =>
{
    var faults = context.RequestServices.GetRequiredService<FaultRegistry>();
    var source = context.Request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
    switch (faults.ModeFor(source))
    {
        case FaultMode.Down:
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new { error = $"{source} temporarily unavailable" });
            return;
        case FaultMode.Slow:
            await Task.Delay(TimeSpan.FromSeconds(5), context.RequestAborted);
            break;
    }
    await next();
});

app.MapGet("/registry/companies", (PersonaStore store) =>
    store.All.Select(p => new { p.Company.Inn, p.Company.Name, p.ShortName, UserName = p.User.Name, UserRole = p.User.Role }));

app.MapGet("/egrul/{inn}", (string inn, PersonaStore store) => store.Find(inn) is { } p
    ? Results.Ok(new
    {
        p.Company.Inn,
        p.Company.Ogrn,
        p.Company.Name,
        p.Company.Form,
        p.Company.Okved,
        Industry = p.Company.Industry.ToUpperInvariant(),
        p.Company.Region,
        p.Company.RegisteredAt,
        p.Company.Director,
        p.Company.Employees,
        p.Flags.Status,
    })
    : Results.NotFound());

app.MapGet("/pb/{inn}", (string inn, PersonaStore store) => store.Find(inn) is { } p
    ? Results.Ok(new { p.Flags.MassAddress, p.Flags.TaxDebt, p.Flags.Bankrupt, p.Flags.AccountsSuspended, p.Flags.EnforcementDebt })
    : Results.NotFound());

app.MapGet("/girbo/{inn}", (string inn, PersonaStore store) => store.Find(inn) is { } p
    ? Results.Ok(new { p.Company.RevenueLastYear, p.Company.RevenuePrevYear })
    : Results.NotFound());

app.MapPost("/bki/reports", (BureauRequest request, PersonaStore store) => store.Find(request.Inn) is { } p
    ? Results.Ok(new
    {
        Loans = p.Bureau.Loans.Select(l => new { Creditor = l.Bank, l.Balance, l.MonthlyPayment }),
        p.Bureau.OverdueNow,
        p.Bureau.Overdue30Last12m,
        p.Bureau.Inquiries30d,
        HasHistory = p.Bureau.HasHistory ?? (p.Bureau.Loans.Count > 0 || p.Bureau.Overdue30Last12m > 0),
    })
    : Results.NotFound());

// Единый реестр субъектов МСП (ФНС): категория по выручке — до 120 млн микро, до 2 млрд малое, иначе среднее
app.MapGet("/rmsp/{inn}", (string inn, PersonaStore store) => store.Find(inn) is { } p
    ? Results.Ok(new
    {
        Included = p.Flags.Status == "ACTIVE",
        Category = p.Company.RevenueLastYear <= 120_000_000 ? "micro" : p.Company.RevenueLastYear <= 2_000_000_000 ? "small" : "medium",
    })
    : Results.NotFound());

app.MapGet("/rko/{inn}/profile", (string inn, PersonaStore store) => store.Find(inn) is { } p
    ? Results.Ok(new
    {
        p.Cash.BalanceToday,
        p.Cash.AvgDailyIncome,
        p.Cash.Seasonality,
        p.Cash.Recurring,
        p.Cash.Noise,
        p.HasStatements,
    })
    : Results.NotFound());

// «Выгрузка из интернет-банка другого банка» в формате 1CClientBankExchange за 6 месяцев — для демо загрузки выписки
app.MapGet("/rko/{inn}/statement-1c", (string inn, PersonaStore store) => store.Find(inn) is { } p
    ? Results.Text(StatementExport.OneC(p, DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3)).AddDays(-1)), "text/plain; charset=utf-8")
    : Results.NotFound());

app.MapGet("/admin/faults", (FaultRegistry faults) => faults.Snapshot());
app.MapPost("/admin/faults", (FaultRequest request, FaultRegistry faults) =>
{
    faults.Set(request.Source, request.Mode);
    return faults.Snapshot();
});

app.MapHealthChecks("/health");
app.Run();

namespace AlfaVovremya.MockExternal
{
    public enum FaultMode
    {
        Ok,
        Down,
        Slow,
    }

    public sealed record FaultRequest(string Source, FaultMode Mode);

    public sealed record BureauRequest(string Inn, string? Kind);

    public sealed class FaultRegistry
    {
        private readonly ConcurrentDictionary<string, FaultMode> _modes = new(StringComparer.OrdinalIgnoreCase);

        public FaultMode ModeFor(string source) =>
            source.Equals("admin", StringComparison.OrdinalIgnoreCase) ? FaultMode.Ok : _modes.GetValueOrDefault(source, FaultMode.Ok);

        public void Set(string source, FaultMode mode) => _modes[source] = mode;

        public IReadOnlyDictionary<string, FaultMode> Snapshot() => new Dictionary<string, FaultMode>(_modes);
    }

    public sealed class PersonaStore(IReadOnlyList<PersonaSeed> all)
    {
        public IReadOnlyList<PersonaSeed> All { get; } = all;

        public PersonaSeed? Find(string inn) => All.FirstOrDefault(p => p.Company.Inn == inn) ?? SyntheticCompanies.Generate(inn);

        public static PersonaStore Load(string path)
        {
            var json = File.ReadAllText(path);
            var personas = JsonSerializer.Deserialize<List<PersonaSeed>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new InvalidOperationException($"Пустой seed: {path}");
            return new PersonaStore(personas);
        }
    }

    public sealed record PersonaSeed(string Id, string ShortName, UserSeed User, CompanySeed Company, BureauSeed Bureau, FlagsSeed Flags, CashSeed Cash, bool HasStatements);
    public sealed record UserSeed(string Name, string Role);
    public sealed record CompanySeed(string Inn, string Ogrn, string Name, string Form, string Okved, string Industry, string Region, string RegisteredAt, string Director, decimal RevenueLastYear, decimal RevenuePrevYear, int Employees);
    public sealed record BureauSeed(List<LoanSeed> Loans, bool OverdueNow, int Overdue30Last12m, int Inquiries30d, bool? HasHistory = null);
    public sealed record LoanSeed(string Bank, decimal Balance, decimal MonthlyPayment);
    public sealed record FlagsSeed(string Status, bool MassAddress, bool TaxDebt, bool Bankrupt = false, bool AccountsSuspended = false, decimal EnforcementDebt = 0);
    public sealed record CashSeed(decimal BalanceToday, decimal AvgDailyIncome, List<decimal> Seasonality, List<RecurringSeed> Recurring, decimal Noise);
    // Для реестра МСП и ЕГРЮЛ синтетических компаний — те же записи, что у демо-персон
    public sealed record RecurringSeed(string Name, decimal Amount, int DayOfMonth, List<int>? Months);
}
