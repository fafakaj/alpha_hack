using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Applications;

public sealed record StatementSource(int Line, int Column, string Section, int Record, string Field, string Text, int Offset);
public sealed record PilotStatement(StatementSummary Summary, IReadOnlyList<StatementSource> Sources);

public sealed partial class StatementParser
{
    private const int MaxOperations = 10000;
    private const int MaxColumns = 64;
    private const int MaxField = 8192;

    public PilotStatement ReadPilot(byte[] bytes, string inn, StatementFormat format, CancellationToken ct)
    {
        if (bytes.Length is 0 || bytes.Length > DocumentPolicy.MaxSizeBytes || Array.IndexOf(bytes, (byte)0) >= 0)
            throw new DomainException("Загрузите банковскую выгрузку до 5 МиБ");
        Stream Open() => new MemoryStream(bytes, writable: false);
        var encoding = StatementEncoding(Open);
        IEnumerable<string> Lines()
        {
            using var stream = Open();
            using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: false);
            while (reader.ReadLine() is { } line)
            {
                ct.ThrowIfCancellationRequested();
                yield return line;
            }
        }

        var sources = new List<StatementSource>();
        if (format == StatementFormat.Csv) InspectCsv(Lines, sources);
        else Inspect1C(Lines(), inn, sources);
        var summary = Parse(Open, inn);
        if (summary.Format != format) throw InvalidExport();
        return new(summary, sources);
    }

    private static DomainException Limit() => new("Выписка превышает лимит разбора. Выгрузите нужный период.");
    private static DomainException InvalidExport() => new("Загрузите исходный банковский CSV или полную выгрузку для 1С.");

    private static void InspectCsv(Func<IEnumerable<string>> lines, List<StatementSource> sources)
    {
        var preamble = lines().Take(MaxCsvPreamble + 1).ToList();
        if (preamble.Any(l => l.Length > MaxField * MaxColumns + MaxColumns - 1)) throw Limit();
        var table = CsvTable(string.Join('\n', preamble)) ?? throw InvalidExport();
        if (table.Columns.Length > MaxColumns) throw Limit();
        if (table.Columns.Distinct().Count() != table.Columns.Length) throw InvalidExport();
        var record = 0;
        var line = 0;
        foreach (var raw in lines())
        {
            line++;
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var cells = raw.Split(table.Separator, MaxColumns + 1);
            if (cells.Length > MaxColumns || cells.Any(cell => cell.Length > MaxField)) throw Limit();
            if (line <= table.Line)
            {
                if (cells.Length == 2)
                    sources.Add(new(line, 2, "Шапка", 0, CsvKey(cells[0].TrimStart('\uFEFF')), raw, cells[0].Length + 1));
                continue;
            }
            if (line == table.Line + 1) continue;
            if (++record > MaxOperations) throw Limit();
            if (cells.Length > table.Columns.Length) throw InvalidExport();
            decimal AmountIn(string name)
            {
                var column = Array.IndexOf(table.Columns, name);
                var value = column < cells.Length ? cells[column].Trim().Trim('"') : "";
                return value == "" ? 0 : Amount(value) ?? throw InvalidExport();
            }
            var incoming = AmountIn("приход");
            var outgoing = AmountIn("расход");
            if (incoming < 0 || outgoing < 0 || (incoming > 0) == (outgoing > 0)) throw InvalidExport();
        }
    }

    private static void Inspect1C(IEnumerable<string> lines, string inn, List<StatementSource> sources)
    {
        var section = "Шапка";
        var record = 0;
        var line = 0;
        var started = false;
        var ended = false;
        string? account = null;
        var party = new Dictionary<string, string>();
        foreach (var raw in lines)
        {
            line++;
            if (raw.Length > MaxField) throw Limit();
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (!started)
            {
                if (raw.TrimStart('\uFEFF', ' ') != ClientBankHeader) throw InvalidExport();
                started = true;
                continue;
            }
            if (ended) throw InvalidExport();
            if (raw == "СекцияРасчСчет" && section == "Шапка") { section = raw; continue; }
            if (raw == "КонецРасчСчет" && section == "СекцияРасчСчет") { section = "Шапка"; continue; }
            if (raw.StartsWith("СекцияДокумент=", StringComparison.Ordinal) && section == "Шапка")
            {
                if (++record > MaxOperations) throw Limit();
                party.Clear();
                section = "СекцияДокумент";
                continue;
            }
            if (raw == "КонецДокумента" && section == "СекцияДокумент")
            {
                var debit = account != null && party.GetValueOrDefault("ПлательщикСчет") == account;
                var credit = account != null && party.GetValueOrDefault("ПолучательСчет") == account;
                if (debit == credit || party.GetValueOrDefault(debit ? "ПлательщикИНН" : "ПолучательИНН") != inn)
                    throw InvalidExport();
                section = "Шапка";
                continue;
            }
            if (raw == "КонецФайла" && section == "Шапка") { ended = true; continue; }
            var eq = raw.IndexOf('=');
            if (eq < 1 || raw.StartsWith("Секция", StringComparison.Ordinal)) throw InvalidExport();
            var key = raw[..eq];
            var value = raw[(eq + 1)..].Trim();
            if (section == "СекцияДокумент")
            {
                if (key is "ПлательщикСчет" or "ПолучательСчет" or "ПлательщикИНН" or "ПолучательИНН")
                    if (!party.TryAdd(key, value)) throw InvalidExport();
            }
            else
            {
                if (key == "РасчСчет")
                {
                    if (account != null && account != value) throw InvalidExport();
                    account = value;
                }
                if (key is "НачальныйОстаток" or "КонечныйОстаток" or "ВсегоПоступило" or "ВсегоСписано" or "РасчСчет")
                    sources.Add(new(line, 1, section, 0, key, raw, eq + 1));
            }
        }
        if (!ended) throw InvalidExport();
    }
}
