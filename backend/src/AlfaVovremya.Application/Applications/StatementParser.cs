using System.Globalization;
using System.Text;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Applications;

/// <summary>Операция по выписке: плюс — поступление, минус — списание.</summary>
public sealed record StatementOperation(DateOnly Date, decimal Amount, string Counterparty, string Purpose);

/// <summary>Результат разбора: операции, период и профиль оборотов для DSCR и прогноза.</summary>
public sealed record ParsedStatement(string Format, DateOnly From, DateOnly To, IReadOnlyList<StatementOperation> Operations, decimal? ClosingBalance, AccountProfile Profile);

/// <summary>
/// Разбор выписки другого банка в профиль денежного потока. Форматы — те, что выгружает любой банк и 1С:
/// «1CClientBankExchange» (стандарт обмена 1С с банком, TXT) и CSV «дата;сумма;контрагент;назначение».
/// Проверки: выписка принадлежит компании заявки, покрывает не меньше 3 месяцев, содержит поступления.
/// Регулярные списания (аренда, зарплата, поставщики) выделяются по контрагенту, встречающемуся в 2+ месяцах.
/// </summary>
public sealed class StatementParser
{
    public const int MinMonths = 3;
    private const int MinOperations = 10;

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static bool LooksLikeStatement(byte[] content)
    {
        var head = Decode(content.Length > 512 ? content[..512] : content).TrimStart('﻿', ' ', '\r', '\n');
        return head.StartsWith("1CClientBankExchange", StringComparison.Ordinal)
            || head.StartsWith("дата;", StringComparison.OrdinalIgnoreCase)
            || head.StartsWith("date;", StringComparison.OrdinalIgnoreCase);
    }

    public ParsedStatement Parse(byte[] content, string companyInn)
    {
        var text = Decode(content).TrimStart('﻿');
        var (format, operations, closing, owner) = text.StartsWith("1CClientBankExchange", StringComparison.Ordinal)
            ? Parse1C(text, companyInn)
            : ParseCsv(text);
        if (owner is not null && owner != companyInn)
            throw new DomainException($"Выписка по счёту другой компании (ИНН {owner}) — загрузите выписку своей компании");
        if (operations.Count < MinOperations)
            throw new DomainException($"В выписке слишком мало операций ({operations.Count}) — нужна полная выписка за последние 6 месяцев");
        var from = operations.Min(o => o.Date);
        var to = operations.Max(o => o.Date);
        var months = (int)Math.Round((to.DayNumber - from.DayNumber + 1) / 30.4);
        if (months < MinMonths)
            throw new DomainException($"Выписка покрывает {Math.Max(months, 0)} мес. — нужно не меньше {MinMonths}, лучше 6");
        if (!operations.Any(o => o.Amount > 0))
            throw new DomainException("В выписке нет поступлений — проверьте, что выгружен расчётный счёт бизнеса");
        return new ParsedStatement(format, from, to, operations, closing, BuildProfile(operations, from, to, closing, months));
    }

    private static AccountProfile BuildProfile(IReadOnlyList<StatementOperation> ops, DateOnly from, DateOnly to, decimal? closing, int months)
    {
        var days = to.DayNumber - from.DayNumber + 1;
        var income = ops.Where(o => o.Amount > 0).Sum(o => o.Amount);
        var avgDaily = Math.Round(income / days, 2);

        // Помесячные поступления → коэффициент вариации (шум) прогноза
        var monthly = ops.Where(o => o.Amount > 0)
            .GroupBy(o => (o.Date.Year, o.Date.Month))
            .Select(g => (double)g.Sum(o => o.Amount))
            .ToList();
        var mean = monthly.Count == 0 ? 0 : monthly.Average();
        var cv = mean == 0 || monthly.Count < 2 ? 0.15 : Math.Sqrt(monthly.Average(v => Math.Pow(v - mean, 2))) / mean;

        // Регулярные списания: один контрагент в 2+ разных месяцах → платёж «в типичный день, средней суммы»
        var recurring = ops.Where(o => o.Amount < 0)
            .GroupBy(o => Normalize(o.Counterparty, o.Purpose))
            .Where(g => g.Select(o => (o.Date.Year, o.Date.Month)).Distinct().Count() >= 2)
            .Select(g =>
            {
                var perMonth = g.GroupBy(o => (o.Date.Year, o.Date.Month)).Select(m => -m.Sum(o => o.Amount)).ToList();
                var day = (int)Math.Round(g.Select(o => o.Date.Day).OrderBy(d => d).ElementAt(g.Count() / 2) * 1.0);
                var activeMonths = g.Select(o => o.Date.Month - 1).Distinct().ToList();
                // Платёж бывает не каждый месяц (квартальный налог) — запоминаем месяцы
                IReadOnlyList<int>? onlyMonths = activeMonths.Count * 2 <= months ? activeMonths : null;
                return new RecurringPayment(Title(g.First()), Math.Round(perMonth.Average(), 0), Math.Clamp(day, 1, 28), onlyMonths);
            })
            .OrderByDescending(r => r.Amount)
            .Take(15)
            .ToList();

        var net = ops.Sum(o => o.Amount);
        return new AccountProfile(
            closing ?? Math.Max(0, net),
            avgDaily,
            Enumerable.Repeat(1m, 12).ToList(),
            recurring,
            (decimal)Math.Round(Math.Clamp(cv, 0.05, 0.5), 3),
            HasStatements: true,
            Source: AccountDataSource.Statement,
            StatementMonths: months);
    }

    // ---------- 1CClientBankExchange ----------

    private static (string, List<StatementOperation>, decimal?, string?) Parse1C(string text, string companyInn)
    {
        var ops = new List<StatementOperation>();
        decimal? closing = null;
        Dictionary<string, string>? doc = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("СекцияДокумент", StringComparison.Ordinal)) doc = new(StringComparer.Ordinal);
            else if (line == "КонецДокумента" && doc is not null)
            {
                if (ToOperation(doc, companyInn) is { } op) ops.Add(op);
                doc = null;
            }
            else if (line.IndexOf('=') is > 0 and var eq)
            {
                var key = line[..eq];
                var value = line[(eq + 1)..].Trim();
                if (doc is not null) doc[key] = value;
                else if (key == "КонечныйОстаток" && TryMoney(value, out var c)) closing = c;
            }
        }
        // Принадлежность компании проверена по каждой операции (ПлательщикИНН / ПолучательИНН)
        return ("1С", ops, closing, null);
    }

    private static StatementOperation? ToOperation(Dictionary<string, string> doc, string companyInn)
    {
        if (!doc.TryGetValue("Сумма", out var sumText) || !TryMoney(sumText, out var sum)) return null;
        var dateText = doc.GetValueOrDefault("ДатаСписано") is { Length: > 0 } written ? written
            : doc.GetValueOrDefault("ДатаПоступило") is { Length: > 0 } received ? received
            : doc.GetValueOrDefault("Дата") ?? "";
        if (!DateOnly.TryParseExact(dateText, "dd.MM.yyyy", Ru, DateTimeStyles.None, out var date)) return null;
        var outgoing = doc.GetValueOrDefault("ПлательщикИНН") == companyInn;
        var incoming = doc.GetValueOrDefault("ПолучательИНН") == companyInn;
        if (!outgoing && !incoming) throw new DomainException("В выписке есть операции, не относящиеся к компании заявки — загрузите выписку своей компании");
        var counterparty = outgoing ? doc.GetValueOrDefault("Получатель1") ?? doc.GetValueOrDefault("Получатель") ?? "" : doc.GetValueOrDefault("Плательщик1") ?? doc.GetValueOrDefault("Плательщик") ?? "";
        return new StatementOperation(date, outgoing ? -sum : sum, counterparty, doc.GetValueOrDefault("НазначениеПлатежа") ?? "");
    }

    // ---------- CSV ----------

    private static (string, List<StatementOperation>, decimal?, string?) ParseCsv(string text)
    {
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0 || !lines[0].Contains(';', StringComparison.Ordinal))
            throw new DomainException("Не удалось разобрать выписку: нужен формат 1С (1CClientBankExchange) или CSV «дата;сумма;контрагент;назначение»");
        var ops = new List<StatementOperation>();
        foreach (var line in lines.Skip(1))
        {
            var cells = line.Split(';');
            if (cells.Length < 2) continue;
            if (!DateOnly.TryParseExact(cells[0].Trim(), ["dd.MM.yyyy", "yyyy-MM-dd"], Ru, DateTimeStyles.None, out var date))
                throw new DomainException($"Не удалось разобрать дату «{Cut(cells[0])}» в выписке");
            if (!TryMoney(cells[1], out var amount))
                throw new DomainException($"Не удалось разобрать сумму «{Cut(cells[1])}» в выписке");
            ops.Add(new StatementOperation(date, amount, cells.ElementAtOrDefault(2)?.Trim() ?? "", cells.ElementAtOrDefault(3)?.Trim() ?? ""));
        }
        return ("CSV", ops, null, null);
    }

    private static bool TryMoney(string text, out decimal value) =>
        decimal.TryParse(text.Trim().Replace(" ", "").Replace(' '.ToString(), "").Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out value);

    private static string Normalize(string counterparty, string purpose) =>
        (counterparty.Length > 0 ? counterparty : purpose).Trim().ToLowerInvariant();

    private static string Title(StatementOperation op)
    {
        var name = op.Purpose.Length > 0 ? op.Purpose : op.Counterparty;
        name = name.Trim();
        return name.Length > 60 ? name[..60] : name.Length == 0 ? "Регулярный платёж" : name;
    }

    private static string Cut(string text) => text.Length > 20 ? text[..20] : text;

    /// <summary>Выгрузки 1С бывают в Windows-1251, CSV — в UTF-8: пробуем UTF-8, при ошибке — 1251.</summary>
    private static string Decode(byte[] content)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1251).GetString(content);
        }
    }
}
