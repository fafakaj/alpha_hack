using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Applications;

/// <summary>
/// Разбор выписки по расчётному счёту. Форматы: 1CClientBankExchange (выгрузка любого банк-клиента для 1С,
/// версия 1.02/1.03, кодировка Windows-1251 или UTF-8) и CSV «Дата;Приход;Расход;Контрагент;ИНН;Назначение».
/// У CSV перед таблицей — шапка банка, как в 1С: «ИНН;…», «Счёт;…», «Входящий остаток;…», «Исходящий остаток;…».
/// Проверки: выписка этой компании, период не меньше 3 месяцев и не старше 45 дней, итоги и остатки выписки сходятся
/// с операциями. Выручка — без переводов со своих счетов и выдач кредитов.
/// </summary>
public sealed partial class StatementParser
{
    public const string ClientBankHeader = "1CClientBankExchange";

    private static readonly Encoding Windows1251;

    static StatementParser()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Windows1251 = Encoding.GetEncoding(1251);
    }

    internal static byte[] Preview(UploadedFile file)
    {
        using var stream = file.OpenRead();
        var prefix = new byte[Math.Min(file.Length, 4096)];
        stream.ReadExactly(prefix);
        return prefix;
    }

    internal static bool LooksLikeStatement(UploadedFile file) => LooksLikeStatement(Preview(file));

    /// <summary>Похоже ли содержимое на выписку — по содержимому, а не по имени файла.</summary>
    public static bool LooksLikeStatement(byte[] content)
    {
        var head = Decode(content.Length > 4096 ? content[..4096] : content);
        return head.TrimStart('﻿', ' ', '\r', '\n').StartsWith(ClientBankHeader, StringComparison.Ordinal) || CsvTable(head) is not null;
    }

    /// <summary>Конец периода выписки не старше стольких дней: по старой выписке не видно, что с бизнесом сейчас.</summary>
    public const int MaxAgeDays = 45;

    /// <param name="today">Сегодня — для проверки свежести; без него свежесть не проверяется (разбор архивной выписки).</param>
    public StatementSummary Parse(byte[] content, string companyInn, DateOnly? today = null) =>
        Parse(() => new MemoryStream(content, writable: false), companyInn, today);

    public StatementSummary Parse(Func<Stream> open, string companyInn, DateOnly? today = null)
    {
        var encoding = StatementEncoding(open);
        IEnumerable<string> Lines()
        {
            using var stream = open();
            using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: false);
            while (reader.ReadLine() is { } line) yield return line;
        }

        var first = Lines().Select(l => l.TrimStart('﻿', ' ')).FirstOrDefault(l => l.Length > 0);
        var (format, account, operations, totals) = first?.StartsWith(ClientBankHeader, StringComparison.Ordinal) == true
            ? ParseClientBank(Lines, companyInn)
            : ParseCsv(Lines, companyInn);
        using var bytes = open();
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));

        if (operations.Count == 0) throw new DomainException("В выписке нет операций");
        var from = totals.From ?? operations.Min(o => o.Date);
        var to = totals.To ?? operations.Max(o => o.Date);
        if (to.DayNumber - from.DayNumber + 1 < StatementSummary.MinDays)
            throw new DomainException("Нужна выписка минимум за 3 месяца — по короткому периоду не видно, как бизнес проходит сезон");
        if (today is { } now && now.DayNumber - to.DayNumber > MaxAgeDays)
            throw new DomainException($"Выписка заканчивается {to:dd.MM.yyyy} — нужна свежая, с концом периода не раньше чем {MaxAgeDays} дней назад. Выгрузите её заново из банк-клиента");

        var inflow = operations.Where(o => o.Inflow).Sum(o => o.Amount);
        var outflow = operations.Where(o => !o.Inflow).Sum(o => o.Amount);
        // Итоги, которые банк-клиент пишет в шапку, должны совпасть с суммой операций: иначе файл правили руками
        if (totals.Inflow is { } declaredIn && Math.Abs(declaredIn - inflow) > 1m
            || totals.Outflow is { } declaredOut && Math.Abs(declaredOut - outflow) > 1m)
            throw new DomainException("Итоги выписки не сходятся с операциями — загрузите исходную выгрузку из банк-клиента");
        var opening = totals.Opening ?? 0m;
        var closing = totals.Closing ?? opening + inflow - outflow;
        if (totals.Opening is not null && totals.Closing is not null && Math.Abs(opening + inflow - outflow - closing) > 1m)
            throw new DomainException("Остатки выписки не сходятся с оборотами — загрузите исходную выгрузку из банк-клиента");

        // Остатки сверены по всем операциям; дальше считаем только выручку
        var revenue = operations.Where(o => o.IsRevenue(companyInn)).ToList();
        var revenueInflow = revenue.Sum(o => o.Amount);

        return new StatementSummary(
            format,
            account,
            companyInn,
            from,
            to,
            operations.Count,
            opening,
            closing,
            revenueInflow,
            outflow,
            operations.Where(o => o.IsDebtService).Sum(o => o.Amount),
            MonthlyInflow(revenue, from, to),
            RecurringOutflows(operations, from, to),
            sha256,
            inflow - revenueInflow,
            totals.From.HasValue && totals.To.HasValue);
    }

    private sealed record Totals(DateOnly? From, DateOnly? To, decimal? Opening, decimal? Closing, decimal? Inflow, decimal? Outflow);

    private static (StatementFormat, string, List<StatementOperation>, Totals) ParseClientBank(Func<IEnumerable<string>> lines, string companyInn)
    {
        var header = new Dictionary<string, string>(StringComparer.Ordinal);
        var inDocument = false;
        var section = "";
        foreach (var raw in lines())
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("СекцияДокумент", StringComparison.Ordinal)) inDocument = true;
            else if (line == "КонецДокумента") inDocument = false;
            else if (line == "СекцияРасчСчет") section = "account";
            else if (line == "КонецРасчСчет") section = "";
            else if (line.IndexOf('=') is var eq and > 0)
            {
                var key = line[..eq];
                var value = line[(eq + 1)..].Trim();
                if (!inDocument && (section == "account" || !header.ContainsKey(key))) header[key] = value;
            }
        }

        var account = header.GetValueOrDefault("РасчСчет") ?? throw new DomainException("В выписке 1С нет расчётного счёта (РасчСчет)");
        var operations = new List<StatementOperation>();
        var ownSideInn = 0;
        foreach (var d in ClientBankDocuments(lines()))
        {
            var outgoing = d.GetValueOrDefault("ПлательщикСчет") == account;
            var incoming = d.GetValueOrDefault("ПолучательСчет") == account;
            if (!outgoing && !incoming) continue;
            var ourInn = outgoing ? d.GetValueOrDefault("ПлательщикИНН") : d.GetValueOrDefault("ПолучательИНН");
            if (ourInn == companyInn) ownSideInn++;
            var date = Date(outgoing ? d.GetValueOrDefault("ДатаСписано") : d.GetValueOrDefault("ДатаПоступило"))
                ?? Date(d.GetValueOrDefault("Дата"))
                ?? throw new DomainException($"В документе №{d.GetValueOrDefault("Номер")} нет даты");
            operations.Add(new StatementOperation(
                date,
                Amount(d.GetValueOrDefault("Сумма")) ?? throw new DomainException($"В документе №{d.GetValueOrDefault("Номер")} нет суммы"),
                incoming && !outgoing,
                (outgoing ? d.GetValueOrDefault("ПолучательИНН") : d.GetValueOrDefault("ПлательщикИНН")) ?? "",
                (outgoing ? d.GetValueOrDefault("Получатель1") ?? d.GetValueOrDefault("Получатель") : d.GetValueOrDefault("Плательщик1") ?? d.GetValueOrDefault("Плательщик")) ?? "",
                d.GetValueOrDefault("НазначениеПлатежа") ?? "",
                (outgoing ? d.GetValueOrDefault("ПолучательСчет") : d.GetValueOrDefault("ПлательщикСчет")) ?? ""));
        }
        // Счёт компании в операциях должен принадлежать ей: выписку чужого счёта не принимаем
        if (operations.Count > 0 && ownSideInn * 2 < operations.Count)
            throw new DomainException($"Это выписка по счёту другой компании — нужна выписка ИНН {companyInn}");

        var totals = new Totals(
            Date(header.GetValueOrDefault("ДатаНачала")),
            Date(header.GetValueOrDefault("ДатаКонца")),
            Amount(header.GetValueOrDefault("НачальныйОстаток")),
            Amount(header.GetValueOrDefault("КонечныйОстаток")),
            Amount(header.GetValueOrDefault("ВсегоПоступило")),
            Amount(header.GetValueOrDefault("ВсегоСписано")));
        return (StatementFormat.ClientBankExchange, account, operations, totals);
    }

    private static IEnumerable<Dictionary<string, string>> ClientBankDocuments(IEnumerable<string> lines)
    {
        Dictionary<string, string>? current = null;
        foreach (var line in lines)
        {
            if (line.StartsWith("СекцияДокумент", StringComparison.Ordinal)) current = new(StringComparer.Ordinal);
            else if (line == "КонецДокумента" && current is not null)
            {
                yield return current;
                current = null;
            }
            else if (current is not null && line.IndexOf('=') is var eq and > 0)
                current[line[..eq]] = line[(eq + 1)..].Trim();
        }
    }

    private static Encoding StatementEncoding(Func<Stream> open)
    {
        var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
        try
        {
            using var stream = open();
            using var reader = new StreamReader(stream, utf8, detectEncodingFromByteOrderMarks: false);
            Span<char> buffer = stackalloc char[2048];
            while (reader.Read(buffer) > 0) { }
            return utf8;
        }
        catch (DecoderFallbackException)
        {
            return Windows1251;
        }
    }

    private static readonly string[] CsvColumns = ["дата", "приход", "расход"];

    /// <summary>Сколько строк шапки банка может стоять перед таблицей операций.</summary>
    private const int MaxCsvPreamble = 20;

    private const string CsvBankHeaderHint =
        "перед таблицей операций нужны строки шапки банка: «ИНН;…», «Счёт;…», «Входящий остаток;…», «Исходящий остаток;…» — или загрузите выгрузку 1С из банк-клиента";

    /// <summary>Строка с колонками таблицы: номер строки, разделитель, колонки.</summary>
    private static (int Line, char Separator, string[] Columns)? CsvTable(string text)
    {
        var lines = text.TrimStart('﻿').Split('\n');
        for (var i = 0; i < Math.Min(lines.Length, MaxCsvPreamble + 1); i++)
            foreach (var separator in new[] { ';', ',' })
            {
                var columns = lines[i].TrimEnd('\r').Split(separator).Select(c => c.Trim().Trim('"').ToLowerInvariant()).ToArray();
                if (CsvColumns.All(c => columns.Contains(c))) return (i, separator, columns);
            }
        return null;
    }

    /// <summary>Ключ шапки CSV без регистра, пробелов и «ё»: «Входящий остаток» → «входящийостаток».</summary>
    private static string CsvKey(string key) => key.Trim().Trim('"').ToLowerInvariant().Replace("ё", "е").Replace(" ", "");

    private static (StatementFormat, string, List<StatementOperation>, Totals) ParseCsv(Func<IEnumerable<string>> lines, string companyInn)
    {
        var preamble = lines().Take(MaxCsvPreamble + 1).ToArray();
        var table = CsvTable(string.Join('\n', preamble))
            ?? throw new DomainException("Не удалось разобрать выписку: нужна выгрузка 1С (1CClientBankExchange) или CSV с колонками «Дата;Приход;Расход»");
        if (preamble.Length > 0) preamble[0] = preamble[0].TrimStart('﻿');

        // Шапка банка: без владельца счёта и остатков самодельный CSV ничем не отличить от выписки
        var head = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in preamble.Take(table.Line))
            if (line.TrimEnd('\r').Split(table.Separator) is [var key, var value, ..] && key.Trim().Length > 0)
                head[CsvKey(key)] = value.Trim().Trim('"');
        string? Head(params string[] keys) => keys.Select(k => head.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        var ownerInn = Head("инн", "иннвладельца", "иннклиента");
        var account = Head("счет", "расчсчет", "расчетныйсчет", "номерсчета");
        var opening = Amount(Head("входящийостаток", "начальныйостаток"));
        var closing = Amount(Head("исходящийостаток", "конечныйостаток"));
        if (ownerInn is null || account is null || opening is null || closing is null)
            throw new DomainException($"В CSV-выписке нет шапки банка: {CsvBankHeaderHint}");
        if (ownerInn != companyInn)
            throw new DomainException($"Это выписка по счёту другой компании — нужна выписка ИНН {companyInn}");
        if (account.Length != 20 || !account.All(char.IsAsciiDigit))
            throw new DomainException($"Номер счёта в шапке выписки — 20 цифр, а указано «{account}»");

        int Col(string name) => Array.IndexOf(table.Columns, name);
        var (date, credit, debit, counterparty, inn, purpose) = (Col("дата"), Col("приход"), Col("расход"), Col("контрагент"), Col("инн"), Col("назначение"));

        var operations = new List<StatementOperation>();
        foreach (var (line, index) in lines().Skip(table.Line + 1).Select((l, i) => (l.TrimEnd('\r'), table.Line + i + 2)))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cells = line.Split(table.Separator).Select(c => c.Trim().Trim('"')).ToArray();
            string Cell(int i) => i >= 0 && i < cells.Length ? cells[i] : "";
            var day = Date(Cell(date)) ?? throw new DomainException($"Строка {index}: не удалось прочитать дату «{Cell(date)}»");
            var inAmount = Amount(Cell(credit)) ?? 0;
            var outAmount = Amount(Cell(debit)) ?? 0;
            if (inAmount <= 0 && outAmount <= 0) throw new DomainException($"Строка {index}: нет суммы прихода или расхода");
            operations.Add(new StatementOperation(day, inAmount > 0 ? inAmount : outAmount, inAmount > 0, Cell(inn), Cell(counterparty), Cell(purpose)));
        }
        var totals = new Totals(Date(Head("периодс", "датаначала")), Date(Head("периодпо", "датаконца")), opening, closing, null, null);
        return (StatementFormat.Csv, account, operations, totals);
    }

    /// <summary>Поступления по календарным месяцам периода; неполный месяц приводится к полному по числу дней.</summary>
    private static IReadOnlyList<decimal> MonthlyInflow(List<StatementOperation> operations, DateOnly from, DateOnly to)
    {
        var result = new List<decimal>();
        for (var month = new DateOnly(from.Year, from.Month, 1); month <= to; month = month.AddMonths(1))
        {
            var start = month < from ? from : month;
            var end = month.AddMonths(1).AddDays(-1) > to ? to : month.AddMonths(1).AddDays(-1);
            var covered = end.DayNumber - start.DayNumber + 1;
            var sum = operations.Where(o => o.Inflow && o.Date >= start && o.Date <= end).Sum(o => o.Amount);
            result.Add(Math.Round(sum * DateTime.DaysInMonth(month.Year, month.Month) / covered, 2));
        }
        return result;
    }

    /// <summary>Регулярный расход — тот же получатель в половине месяцев и больше; сумма — средняя за месяц периода.</summary>
    private static IReadOnlyList<StatementOutflow> RecurringOutflows(List<StatementOperation> operations, DateOnly from, DateOnly to)
    {
        var months = (to.DayNumber - from.DayNumber + 1) / 30.4m;
        return operations
            .Where(o => !o.Inflow)
            .GroupBy(o => string.IsNullOrEmpty(o.CounterpartyInn) ? o.Counterparty : o.CounterpartyInn)
            .Where(g => g.Select(o => (o.Date.Year, o.Date.Month)).Distinct().Count() * 2 >= Math.Ceiling(months))
            .Select(g =>
            {
                var days = g.Select(o => o.Date.Day).Order().ToList();
                var name = g.Select(o => o.Purpose).FirstOrDefault(p => p.Length > 0) is { } p ? Short(p) : g.First().Counterparty;
                return new StatementOutflow(name, Math.Round(g.Sum(o => o.Amount) / months, 2), days[days.Count / 2]);
            })
            .OrderByDescending(r => r.MonthlyAmount)
            .ToList();
    }

    private static string Short(string purpose)
    {
        var cut = purpose.IndexOfAny(['.', ',', ';', '(']);
        var text = cut > 0 ? purpose[..cut] : purpose;
        return text.Length > 60 ? text[..60] : text;
    }

    private static string Decode(byte[] content)
    {
        // Банк-клиенты 1С по умолчанию пишут в Windows-1251; UTF-8 узнаём по строгому декодированию
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            return Windows1251.GetString(content);
        }
    }

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, ["dd.MM.yyyy", "yyyy-MM-dd", "dd/MM/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static decimal? Amount(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = value.Replace(" ", "").Replace(" ", "").Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ? amount : null;
    }
}
