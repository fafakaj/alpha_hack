// Имитация внешних систем для автономной проверки: ЕГРЮЛ/ЕГРИП, «Прозрачный бизнес», ГИР БО, БКИ, РКО.
// Контракты упрощены, но сохраняют смысл интеграций. Данные — seed/personas.json (синтетика).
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
builder.Services.AddSingleton(_ => PersonaStore.Load(builder.Configuration["Seed:Path"] ?? "seed/personas.json", builder.Configuration.GetValue("Seed:Synthesize", false), builder.Configuration.GetValue("Seed:SyntheticBankClient", false)));
builder.Services.AddSingleton<FaultRegistry>();
builder.Services.AddSingleton<IncomeRegistry>();
builder.Services.AddHealthChecks();

var app = builder.Build();

app.Use(async (context, next) =>
{
    var faults = context.RequestServices.GetRequiredService<FaultRegistry>();
    var source = context.Request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
    // Сбой — на весь источник или только для одной компании: параллельные тесты не мешают друг другу
    switch (faults.ModeFor(source, await InnOfAsync(context.Request)))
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
    store.All.Select(p => new { p.Company.Inn, p.Company.Name, p.ShortName, p.Company.Industry, UserName = p.User.Name, UserRole = p.User.Role }));

app.MapGet("/egrul/{inn}", (string inn, PersonaStore store) => store.Find(inn) is { } p
    ? Results.Ok(new
    {
        p.Company.Inn,
        p.Company.Ogrn,
        Synthetic = p.Id == "synthetic-" + inn,
        p.Company.Name,
        p.ShortName,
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
    ? Results.Ok(new { p.Company.RevenueLastYear, p.Company.RevenuePrevYear, p.Company.VatPayer })
    : Results.NotFound());

app.MapPost("/bki/reports", (BureauRequest request, PersonaStore store) => store.Find(request.Inn) is { } p
    ? Results.Ok(new
    {
        Loans = p.Bureau.Loans.Select(l => new { Creditor = l.Bank, l.Balance, l.MonthlyPayment, l.FloatingRate }),
        p.Bureau.OverdueNow,
        p.Bureau.Overdue30Last12m,
        p.Bureau.Inquiries30d,
    })
    : Results.NotFound());

app.MapGet("/rko/{inn}/profile", (string inn, PersonaStore store, IncomeRegistry incomes) => store.Find(inn) is { } p
    ? Results.Ok(new
    {
        BalanceToday = p.Cash.BalanceToday - incomes.SpentBy(inn),
        p.Cash.AvgDailyIncome,
        p.Cash.Seasonality,
        p.Cash.Recurring,
        p.Cash.Noise,
        p.HasStatements,
        RecentIncomeFactor = incomes.FactorFor(inn),
    })
    : Results.NotFound());

// Компания теста: профиль из образца персоны под своим ИНН
app.MapPost("/admin/companies", (CompanyRequest request, PersonaStore store) =>
    store.Add(request.Inn, request.Template) ? Results.Ok(new { request.Inn }) : Results.NotFound(new { error = "нет такого образца" }));

app.MapGet("/admin/faults", (FaultRegistry faults) => faults.Snapshot());
app.MapPost("/admin/faults", (FaultRequest request, FaultRegistry faults) =>
{
    faults.Set(request.Source, request.Mode, request.Inn);
    return faults.Snapshot();
});

// «Поступления упали»: по ИНН и доле от обычных. 1 — вернуть как было
app.MapGet("/admin/incomes", (IncomeRegistry incomes) => incomes.Snapshot());
app.MapPost("/admin/incomes", (IncomeRequest request, IncomeRegistry incomes) =>
{
    if (request.Factor is < 0 or > 2) return Results.BadRequest(new { error = "factor: 0…2" });
    incomes.Set(request.Inn, request.Factor, request.Spent);
    return Results.Ok(incomes.Snapshot());
});

app.MapHealthChecks("/health");
app.Run();

// ИНН: второй сегмент пути (egrul, pb, girbo, rko) или тело запроса в бюро
static async Task<string?> InnOfAsync(HttpRequest request)
{
    if (!request.Path.StartsWithSegments("/bki")) return request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1);
    request.EnableBuffering();
    try
    {
        return (await JsonSerializer.DeserializeAsync<BureauRequest>(request.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web)))?.Inn;
    }
    catch (JsonException)
    {
        return null;
    }
    finally
    {
        request.Body.Position = 0;
    }
}

namespace AlfaVovremya.MockExternal
{
    public enum FaultMode
    {
        Ok,
        Down,
        Slow,
    }

    public sealed record FaultRequest(string Source, FaultMode Mode, string? Inn = null);

    public sealed record CompanyRequest(string Inn, string Template);

    public sealed record IncomeRequest(string Inn, decimal Factor, decimal Spent = 0);

    public sealed class IncomeRegistry
    {
        private readonly ConcurrentDictionary<string, decimal> _factors = new();

        public decimal FactorFor(string inn) => _factors.GetValueOrDefault(inn, 1);

        private readonly ConcurrentDictionary<string, decimal> _spent = new();

        /// <summary>Деньги кредита, потраченные на цель: в выписке образца такой покупки нет.</summary>
        public decimal SpentBy(string inn) => _spent.GetValueOrDefault(inn);

        public void Set(string inn, decimal factor, decimal spent)
        {
            if (spent == 0) _spent.TryRemove(inn, out _);
            else _spent[inn] = spent;
            if (factor == 1) _factors.TryRemove(inn, out _);
            else _factors[inn] = factor;
        }

        public IReadOnlyDictionary<string, decimal> Snapshot() => new Dictionary<string, decimal>(_factors);
    }

    public sealed record BureauRequest(string Inn, string? Kind);

    public sealed class FaultRegistry
    {
        private readonly ConcurrentDictionary<string, FaultMode> _modes = new(StringComparer.OrdinalIgnoreCase);

        public FaultMode ModeFor(string source, string? inn) =>
            source.Equals("admin", StringComparison.OrdinalIgnoreCase) ? FaultMode.Ok
            : inn is not null && _modes.TryGetValue($"{source}:{inn}", out var own) ? own
            : _modes.GetValueOrDefault(source, FaultMode.Ok);

        public void Set(string source, FaultMode mode, string? inn)
        {
            var key = inn is null ? source : $"{source}:{inn}";
            if (inn is not null && mode == FaultMode.Ok) _modes.TryRemove(key, out _);
            else _modes[key] = mode;
        }

        public IReadOnlyDictionary<string, FaultMode> Snapshot() => new Dictionary<string, FaultMode>(_modes);
    }

    /// <summary>Демо-персоны, компании тестов и — если включено — новые компании: профиль по ИНН, всегда один и тот же (J16-R5).</summary>
    public sealed class PersonaStore(IReadOnlyList<PersonaSeed> all, bool synthesize, bool syntheticBankClient = false)
    {
        private readonly ConcurrentDictionary<string, PersonaSeed> _added = new();

        /// <summary>Список демо-компаний: добавленных и синтетических в нём нет.</summary>
        public IReadOnlyList<PersonaSeed> All { get; } = all;

        public PersonaSeed? Find(string inn) =>
            All.FirstOrDefault(p => p.Company.Inn == inn) ?? (_added.TryGetValue(inn, out var added) ? added : synthesize && ValidInn(inn) ? Synthesize(inn) : null);

        public bool Add(string inn, string template)
        {
            if (All.FirstOrDefault(p => p.Id == template) is not { } sample || !ValidInn(inn) || All.Any(p => p.Company.Inn == inn)) return false;
            _added[inn] = Clone(sample, inn, $"{sample.Company.Name} (тест {inn[^4..]})");
            return true;
        }

        /// <summary>Для нового ИНН строим отдельную синтетическую запись. Выписку клиент предоставляет сам.</summary>
        private PersonaSeed Synthesize(string inn)
        {
            var individual = inn.Length == 12;
            var form = individual ? "ИП" : "ООО";
            var name = $"{form} «Компания {inn}» (синтетика)";
            var director = $"Представитель компании {inn}";
            var ogrnBase = (individual ? "32" : "12") + inn;
            var ogrn = ogrnBase + (long.Parse(ogrnBase, System.Globalization.CultureInfo.InvariantCulture) % (individual ? 13 : 11) % 10);
            var size = inn.Sum(c => c - '0') % 20 + 1;
            var revenue = 1_000_000m * size;
            var company = new CompanySeed(inn, ogrn, name, form, "47.19 Розничная торговля", "retail", $"Регион {inn[..2]}",
                new DateOnly(2022, size % 12 + 1, size).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                director, revenue, revenue * 0.9m, size);
            return new PersonaSeed("synthetic-" + inn, name, new UserSeed(director, "Владелец"), company,
                new BureauSeed([], false, 0, 0), new FlagsSeed("ACTIVE", false, false),
                new CashSeed(revenue / 12m, revenue / 365m, Enumerable.Repeat(1m, 12).ToList(), [], 0m), syntheticBankClient);
        }

        private static PersonaSeed Clone(PersonaSeed sample, string inn, string name) => sample with { Company = sample.Company with { Inn = inn, Name = name }, ShortName = name };

        private static bool ValidInn(string inn)
        {
            if (inn.Length is not (10 or 12) || !inn.All(char.IsAsciiDigit)) return false;
            static int Control(string value, params int[] weights) => weights.Select((w, i) => w * (value[i] - '0')).Sum() % 11 % 10;
            return inn.Length == 10
                ? Control(inn, 2, 4, 10, 3, 5, 9, 4, 6, 8) == inn[9] - '0'
                : Control(inn, 7, 2, 4, 10, 3, 5, 9, 4, 6, 8) == inn[10] - '0' && Control(inn, 3, 7, 2, 4, 10, 3, 5, 9, 4, 6, 8) == inn[11] - '0';
        }

        public static PersonaStore Load(string path, bool synthesize, bool syntheticBankClient = false)
        {
            var json = File.ReadAllText(path);
            var personas = JsonSerializer.Deserialize<List<PersonaSeed>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new InvalidOperationException($"Пустой seed: {path}");
            return new PersonaStore(personas, synthesize, syntheticBankClient);
        }
    }

    public sealed record PersonaSeed(string Id, string ShortName, UserSeed User, CompanySeed Company, BureauSeed Bureau, FlagsSeed Flags, CashSeed Cash, bool HasStatements);
    public sealed record UserSeed(string Name, string Role);
    public sealed record CompanySeed(string Inn, string Ogrn, string Name, string Form, string Okved, string Industry, string Region, string RegisteredAt, string Director, decimal RevenueLastYear, decimal RevenuePrevYear, int Employees, bool VatPayer = false);
    public sealed record BureauSeed(List<LoanSeed> Loans, bool OverdueNow, int Overdue30Last12m, int Inquiries30d);
    public sealed record LoanSeed(string Bank, decimal Balance, decimal MonthlyPayment, bool FloatingRate = false);
    public sealed record FlagsSeed(string Status, bool MassAddress, bool TaxDebt, bool Bankrupt = false, bool AccountsSuspended = false, decimal EnforcementDebt = 0);
    public sealed record CashSeed(decimal BalanceToday, decimal AvgDailyIncome, List<decimal> Seasonality, List<RecurringSeed> Recurring, decimal Noise);
    public sealed record RecurringSeed(string Name, decimal Amount, int DayOfMonth, List<int>? Months);
}
