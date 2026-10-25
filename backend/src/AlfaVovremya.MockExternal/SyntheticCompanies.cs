namespace AlfaVovremya.MockExternal;

/// <summary>
/// Синтетическая компания для любого ИНН с корректной контрольной суммой, которого нет среди демо-персон.
/// Генерация детерминирована по ИНН: один и тот же ИНН всегда даёт ту же компанию, счёт и кредитную историю.
/// Так проверяющий может пройти путь «своим» ИНН, а не только пятью зашитыми. Реальным компаниям не соответствует.
/// </summary>
public static class SyntheticCompanies
{
    private static readonly (string Industry, string Okved, string Activity, decimal DailyIncome)[] Profiles =
    [
        ("horeca", "56.10 Деятельность ресторанов и кафе", "Кафе", 45_000),
        ("logistics", "49.41 Деятельность автомобильного грузового транспорта", "Грузоперевозки", 160_000),
        ("construction", "43.39 Производство прочих отделочных работ", "Отделочные работы", 110_000),
        ("retail", "47.19 Торговля розничная в неспециализированных магазинах", "Магазин", 60_000),
        ("manufacturing", "25.62 Обработка металлических изделий", "Металлообработка", 240_000),
    ];

    private static readonly string[] Regions = ["Москва", "Санкт-Петербург", "Казань", "Екатеринбург", "Новосибирск", "Самара", "Краснодар", "Нижний Новгород"];
    private static readonly string[] Surnames = ["Иванов", "Кузнецов", "Соколов", "Попов", "Лебедев", "Новиков", "Морозов", "Волков"];
    private static readonly string[] Names = ["Алексей", "Мария", "Дмитрий", "Елена", "Сергей", "Ольга", "Павел", "Наталья"];
    private static readonly string[] Brands = ["Север", "Вектор", "Гранит", "Престиж", "Ладья", "Меридиан", "Атлас", "Профиль"];

    public static bool IsValidInn(string? value)
    {
        static int Control(string v, int[] w) => w.Select((k, i) => k * (v[i] - '0')).Sum() % 11 % 10;
        if (value is null || (value.Length != 10 && value.Length != 12) || !value.All(char.IsAsciiDigit)) return false;
        return value.Length == 10
            ? Control(value, [2, 4, 10, 3, 5, 9, 4, 6, 8]) == value[9] - '0'
            : Control(value, [7, 2, 4, 10, 3, 5, 9, 4, 6, 8]) == value[10] - '0' && Control(value, [3, 7, 2, 4, 10, 3, 5, 9, 4, 6, 8]) == value[11] - '0';
    }

    public static PersonaSeed? Generate(string inn)
    {
        if (!IsValidInn(inn)) return null;
        var rng = new Random(Seed(inn));
        var ip = inn.Length == 12;
        var profile = Profiles[rng.Next(Profiles.Length)];
        var region = Regions[rng.Next(Regions.Length)];
        var surname = Surnames[rng.Next(Surnames.Length)];
        var first = Names[rng.Next(Names.Length)];
        var female = first is "Мария" or "Елена" or "Ольга" or "Наталья";
        var person = $"{surname}{(female ? "а" : "")} {first}";
        var ageMonths = 8 + rng.Next(150);
        var registeredAt = new DateOnly(2026, 10, 1).AddMonths(-ageMonths);
        var scale = 0.6m + (decimal)rng.NextDouble() * 1.2m;
        var daily = Math.Round(profile.DailyIncome * scale / 1000) * 1000;
        var monthlyIncome = daily * 30.4m;
        var revenue = Math.Round(monthlyIncome * 12 / 100_000) * 100_000;
        var growth = 0.85m + (decimal)rng.NextDouble() * 0.35m;
        var hasLoans = rng.NextDouble() < 0.6;
        var loanPayment = hasLoans ? Math.Round(monthlyIncome * (0.03m + (decimal)rng.NextDouble() * 0.07m) / 1000) * 1000 : 0;

        // Регулярные расходы — около 82% поступлений: бизнес в плюсе, но с внутримесячными просадками
        decimal Part(decimal share) => Math.Round(monthlyIncome * share / 1000) * 1000;
        var recurring = new List<RecurringSeed>
        {
            new("Аренда", Part(0.12m), 1 + rng.Next(5), null),
            new("Зарплата", Part(0.25m), 5, null),
            new("Зарплата (аванс)", Part(0.12m), 20, null),
            new("Поставщики", Part(0.22m), 8 + rng.Next(10), null),
            new("Страховые взносы", Part(0.07m), 28, null),
            new("Налог за квартал", Part(0.12m), 28, [0, 3, 6, 9]),
        };
        if (hasLoans) recurring.Add(new RecurringSeed("Кредит", loanPayment, 15, null));

        var name = ip ? $"ИП {surname}{(female ? "а" : "")} {first} {(female ? "Сергеевна" : "Сергеевич")}" : $"ООО «{Brands[rng.Next(Brands.Length)]}»";
        return new PersonaSeed(
            "synthetic-" + inn,
            $"{profile.Activity} {name}",
            new UserSeed(person, ip ? "Индивидуальный предприниматель" : "Генеральный директор"),
            new CompanySeed(inn, (ip ? "3" : "1") + inn.PadLeft(12, '0')[..12], name, ip ? "ИП" : "ООО", profile.Okved, profile.Industry, region,
                registeredAt.ToString("yyyy-MM-dd"), $"{surname}{(female ? "а" : "")} {first[0]}. С.", revenue, Math.Round(revenue / growth / 100_000) * 100_000, 3 + rng.Next(60)),
            new BureauSeed(
                hasLoans ? [new LoanSeed("Сторонний банк", loanPayment * (6 + rng.Next(24)), loanPayment)] : [],
                false,
                hasLoans && rng.NextDouble() < 0.12 ? 1 : 0,
                rng.Next(3),
                hasLoans || rng.NextDouble() < 0.3),
            new FlagsSeed("ACTIVE", rng.NextDouble() < 0.04, false),
            new CashSeed(Part(0.6m), daily, [0.9m, 0.9m, 0.95m, 1m, 1.05m, 1.1m, 1.1m, 1.05m, 1m, 1m, 0.95m, 1m], recurring, 0.15m),
            rng.NextDouble() < 0.8);
    }

    private static int Seed(string text)
    {
        var h = 2166136261u;
        foreach (var ch in text) h = unchecked((h ^ ch) * 16777619u);
        return unchecked((int)h);
    }
}
