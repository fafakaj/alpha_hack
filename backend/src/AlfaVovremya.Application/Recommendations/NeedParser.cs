using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AlfaVovremya.Application.Ai;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Application.Recommendations;

/// <summary>Зачем бизнесу деньги — от цели зависит, какие продукты вообще допустимы.</summary>
public enum LoanPurpose
{
    CashGap,
    Inventory,
    Equipment,
    NewLocation,
    Vehicle,
    RealEstate,
    Refinance,
    Tender,
    Other,
}

/// <summary>Потребность клиента в полях заявки. Source: "llm" — разобрала модель, "rules" — правила. AmountSource: "radar" — сумму подставил радар.</summary>
public sealed record ParsedNeed(
    LoanPurpose? Purpose,
    decimal? Amount,
    int? TermMonths,
    bool? Collateral,
    int? UrgencyDays,
    double Confidence,
    IReadOnlyList<string> Missing,
    string Source,
    string? AmountSource = null);

/// <summary>
/// Разбор свободного текста «нужно 3 млн на закупку под контракт» в поля заявки (research/02 §B.3).
/// LLM с открытыми весами отвечает строго по JSON-схеме и ничего не решает; числа, найденные в тексте правилами,
/// важнее чисел модели — так небольшая модель не подменит сумму. Без LLM работает разбор правилами.
/// </summary>
public sealed partial class NeedParser(ILlmClient llm, ILogger<NeedParser> logger)
{
    public const int MaxTextLength = 500;

    private static readonly (LoanPurpose Purpose, string Title, string[] Keywords)[] Purposes =
    [
        (LoanPurpose.Tender, "участие в госзакупке", ["тендер", "госзакуп", "44-фз", "223-фз", "аукцион", "обеспечение заявки", "обеспечение контракта"]),
        (LoanPurpose.Refinance, "рефинансирование", ["рефинанс", "перекредит", "погасить кредит", "закрыть кредит"]),
        (LoanPurpose.CashGap, "кассовый разрыв", ["зарплат", "налог", "разрыв", "аренд", "ндс", "не хватает", "кассов", "поставщику"]),
        (LoanPurpose.Vehicle, "транспорт", ["машин", "тягач", "грузов", "транспорт", "автомоб", "фургон", "прицеп", "спецтехник", "газел"]),
        (LoanPurpose.RealEstate, "недвижимость или модернизация", ["помещ", "недвиж", "цех", "склад", "модерниз", "здани"]),
        (LoanPurpose.NewLocation, "новая точка или расширение", ["точк", "филиал", "открыт", "расшир", "втора", "втору", "второй", "второе", "еще один", "еще одну"]),
        (LoanPurpose.Equipment, "оборудование", ["оборуд", "кофемашин", "станок", "станк", "печь", "печи", "техник", "ремонт"]),
        (LoanPurpose.Inventory, "закупка товара", ["закуп", "товар", "сырь", "поставщ", "контракт", "партию", "партии"]),
    ];

    public static string Title(LoanPurpose purpose) =>
        Purposes.FirstOrDefault(p => p.Purpose == purpose).Title ?? "другая цель";

    public async Task<ParsedNeed> ParseAsync(string text, CancellationToken ct)
    {
        var clean = text.Length > MaxTextLength ? text[..MaxTextLength] : text;
        var rules = ParseWithRules(clean);
        if (!await llm.IsAvailableAsync(ct)) return rules;
        try
        {
            var json = await llm.CompleteJsonAsync(
                [LlmMessage.System(SystemPrompt), LlmMessage.User(clean)],
                Schema,
                ct);
            return Merge(clean, rules, FromLlm(json));
        }
        catch (Exception ex) when (ex is LlmUnavailableException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            logger.LogInformation("LLM не разобрала запрос ({Error}) — используем правила", ex.Message);
            return rules;
        }
    }

    public static ParsedNeed ParseWithRules(string text)
    {
        var t = DigitGroups().Replace(text.ToLowerInvariant().Replace('ё', 'е'), "");
        var words = Words().Split(t);
        // Ключ из одного слова ищем по началу слов: «кофемашина» — оборудование, а не «машина»
        bool Has(string keyword) => keyword.Contains(' ') || keyword.Contains('-') ? t.Contains(keyword) : words.Any(w => w.StartsWith(keyword, StringComparison.Ordinal));
        var purpose = Purposes.Where(p => p.Keywords.Any(Has)).Select(p => (LoanPurpose?)p.Purpose).FirstOrDefault();
        // «На открытие ... в арендованном помещении»: цель явно названа, место ведения бизнеса вторично.
        if (purpose is LoanPurpose.CashGap or LoanPurpose.RealEstate && OpeningBusinessLocation().IsMatch(t))
            purpose = LoanPurpose.NewLocation;
        if (purpose is null && words.Any(w => w is "фура" or "фуры" or "фуру" or "фур" or "фурам" or "фурами" or "фурах" or "фуре" or "фурой"))
            purpose = LoanPurpose.Vehicle;
        var amount = ParseAmount(t);
        var term = ParseTerm(t);
        bool? collateral = t.Contains("залог") ? !t.Contains("без залог") : null;
        int? urgency = t.Contains("срочно") || t.Contains("сегодня") || t.Contains("завтра") ? 3 : null;
        return Build(purpose, amount, term, collateral, urgency, "rules");
    }

    private static ParsedNeed Build(LoanPurpose? purpose, decimal? amount, int? term, bool? collateral, int? urgency, string source)
    {
        var missing = new List<string>();
        if (purpose is null) missing.Add("цель");
        if (amount is null) missing.Add("сумма");
        if (term is null) missing.Add("срок");
        var confidence = (purpose is null ? 0 : 0.5) + (amount is null ? 0 : 0.35) + (term is null ? 0 : 0.15);
        return new ParsedNeed(purpose, amount, term, collateral, urgency, Math.Round(confidence, 2), missing, source);
    }

    /// <summary>Числа из текста, найденные правилами, важнее чисел модели; цель модель понимает лучше.</summary>
    private static ParsedNeed Merge(string text, ParsedNeed rules, ParsedNeed model) => Build(
        rules.Purpose == LoanPurpose.NewLocation && OpeningBusinessLocation().IsMatch(text) ? rules.Purpose : model.Purpose ?? rules.Purpose,
        rules.Amount ?? model.Amount,
        rules.TermMonths ?? model.TermMonths,
        rules.Collateral ?? (CollateralMention().IsMatch(text) ? model.Collateral : null),
        rules.UrgencyDays ?? model.UrgencyDays,
        "llm");

    private static ParsedNeed FromLlm(string json)
    {
        using var doc = JsonDocument.Parse(LlmText.Clean(json));
        var root = doc.RootElement;
        LoanPurpose? purpose = root.TryGetProperty("purpose", out var p) && p.ValueKind == JsonValueKind.String
            && Enum.TryParse<LoanPurpose>(p.GetString()!.Replace("_", ""), ignoreCase: true, out var parsed) ? parsed : null;
        decimal? amount = Number(root, "amount_rub") is { } a && a is >= 10_000 and <= 1_000_000_000 ? Math.Round(a / 1000) * 1000 : null;
        int? term = Number(root, "term_months") is { } m && m is >= 1 and <= 240 ? (int)m : null;
        bool? collateral = root.TryGetProperty("collateral", out var c) && c.ValueKind is JsonValueKind.True or JsonValueKind.False ? c.GetBoolean() : null;
        int? urgency = Number(root, "urgency_days") is { } u && u is >= 0 and <= 365 ? (int)u : null;
        return Build(purpose, amount, term, collateral, urgency, "llm");
    }

    private static decimal? Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;

    [GeneratedRegex(@"[^\p{L}\d-]+")]
    private static partial Regex Words();

    [GeneratedRegex(@"\bна\s+открытие\s+(?:(?:нов|ещ[её]|одн|перв|втор|трет|дополнительн)\p{L}*\s+){0,3}(?:точк|филиал|магазин|офис|салон|хостел|кафе|цех|склад|ресторан|предприяти|производств|бизнес)\p{L}*\b", RegexOptions.IgnoreCase)]
    private static partial Regex OpeningBusinessLocation();

    [GeneratedRegex(@"\b(?:залог|закладыв|залож|обремен|обеспечени)\p{L}*\b", RegexOptions.IgnoreCase)]
    private static partial Regex CollateralMention();

    /// <summary>«2 000 000» → «2000000».</summary>
    [GeneratedRegex(@"(?<=\d)[\s  ](?=\d{3}\b)")]
    private static partial Regex DigitGroups();

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*(млн|миллион|mln|м\b|тыс|т\.р|к\b|k\b|руб|₽|р\b)?")]
    private static partial Regex AmountPattern();

    [GeneratedRegex(@"(?:на|срок(?:ом)?)\s+(\d+|полгода|полтора года|пару лет|год|два года|три года)\s*(мес|год|лет|г\b)?")]
    private static partial Regex TermPattern();

    [GeneratedRegex(@"(?<![\d.,]\s*)(полтора|полторы|один|одна|два|две|три|четыре|пять|шесть|семь|восемь|девять|десять|пятнадцать|двадцать|тридцать|сто|двести|триста|четыреста|пятьсот)?\s*(миллион\w*|млн|тысяч\w*|тыс)")]
    private static partial Regex WordAmountPattern();

    private static readonly Dictionary<string, string> WordNumbers = new()
    {
        ["полтора"] = "1.5", ["полторы"] = "1.5", ["один"] = "1", ["одна"] = "1", ["два"] = "2", ["две"] = "2", ["три"] = "3",
        ["четыре"] = "4", ["пять"] = "5", ["шесть"] = "6", ["семь"] = "7", ["восемь"] = "8", ["девять"] = "9", ["десять"] = "10",
        ["пятнадцать"] = "15", ["двадцать"] = "20", ["тридцать"] = "30", ["сто"] = "100", ["двести"] = "200", ["триста"] = "300",
        ["четыреста"] = "400", ["пятьсот"] = "500",
    };

    /// <summary>«полтора миллиона» → «1.5 млн», «миллион» → «1 млн», «полмиллиона» → «0.5 млн»: суммы словами без LLM.</summary>
    private static string NumbersFromWords(string t) =>
        WordAmountPattern().Replace(t.Replace("полмиллиона", "0.5 млн").Replace("пол миллиона", "0.5 млн"), m =>
        {
            var unit = m.Groups[2].Value.StartsWith("тыс") ? "тыс" : "млн";
            var word = m.Groups[1].Value;
            return word.Length > 0 ? $"{WordNumbers[word]} {unit}" : $"1 {unit}";
        });

    private static decimal? ParseAmount(string t)
    {
        t = NumbersFromWords(t);
        foreach (Match m in AmountPattern().Matches(t))
        {
            var n = decimal.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            var unit = m.Groups[2].Value;
            decimal value = unit switch
            {
                "млн" or "миллион" or "mln" or "м" => n * 1_000_000,
                "тыс" or "т.р" or "к" or "k" => n * 1_000,
                _ => n,
            };
            // «на 6 месяцев», «на 2 года» — это срок, а не сумма
            var after = t[(m.Index + m.Length)..].TrimStart();
            if (unit.Length == 0 && (after.StartsWith("мес") || after.StartsWith("год") || after.StartsWith("лет") || after.StartsWith("дн"))) continue;
            if (value >= 10_000) return value;
        }
        return null;
    }

    private static int? ParseTerm(string t)
    {
        foreach (Match m in TermPattern().Matches(t))
        {
            var word = m.Groups[1].Value;
            var unit = m.Groups[2].Value;
            int? months = word switch
            {
                "полгода" => 6,
                "полтора года" => 18,
                "пару лет" => 24,
                "год" => 12,
                "два года" => 24,
                "три года" => 36,
                _ when unit.Length == 0 => null, // «на 3 млн» — это сумма, а не срок
                _ => int.Parse(word, CultureInfo.InvariantCulture) * (unit == "мес" ? 1 : 12),
            };
            if (months is >= 1 and <= 240) return months;
        }
        return null;
    }

    private const string SystemPrompt = """
        Ты разбираешь запрос предпринимателя к банку в поля заявки на кредит. Верни только JSON по схеме.
        purpose: CASH_GAP — зарплата, налоги, аренда, кассовый разрыв; INVENTORY — закупка товара или сырья;
        EQUIPMENT — оборудование, ремонт; NEW_LOCATION — новая точка, расширение; VEHICLE — транспорт, спецтехника;
        REAL_ESTATE — помещение, цех, модернизация; REFINANCE — погасить другой кредит; TENDER — госзакупки, обеспечение
        контракта; OTHER — иное.
        Цель — на что клиент потратит деньги. Открытие ещё одной точки относится к NEW_LOCATION, в том числе в арендуемом помещении.
        amount_rub — сумма в рублях числом («2 млн» = 2000000, «полтора миллиона» = 1500000), null если не названа.
        term_months — срок в месяцах, null если не назван. collateral — true, если клиент готов дать залог, false — если
        «без залога», иначе null. urgency_days — через сколько дней нужны деньги, null если не сказано.
        Не придумывай значения, которых нет в тексте: лучше null.
        """;

    private static readonly JsonElement Schema = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "purpose": { "type": "string", "enum": ["CASH_GAP", "INVENTORY", "EQUIPMENT", "NEW_LOCATION", "VEHICLE", "REAL_ESTATE", "REFINANCE", "TENDER", "OTHER"] },
            "amount_rub": { "type": ["number", "null"] },
            "term_months": { "type": ["integer", "null"] },
            "collateral": { "type": ["boolean", "null"] },
            "urgency_days": { "type": ["integer", "null"] }
          },
          "required": ["purpose", "amount_rub", "term_months", "collateral", "urgency_days"]
        }
        """).RootElement;
}
