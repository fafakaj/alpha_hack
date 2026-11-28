using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Collection;
using AlfaVovremya.Domain.Common;
using static AlfaVovremya.Infrastructure.Documents.PilotReadBudget;

namespace AlfaVovremya.Infrastructure.Documents;

internal sealed partial class PilotDocumentReader(IPilotModelRouter? routing = null) : IPilotDocumentReader
{
    private readonly SemaphoreSlim slots = new(2);

    public async Task<PilotDocumentReadResult> ReadAsync(string fileName, string contentType, ReadOnlyMemory<byte> content,
        string tenantInn, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (content.Length is 0 or > (int)DocumentPolicy.MaxSizeBytes)
            return new(PilotReadStatus.Rejected, "", [], "file_size");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        if (!await slots.WaitAsync(0, cancellationToken))
            return new(PilotReadStatus.Rejected, "", [], "parser_busy");
        try
        {
            var result = await Decode(fileName, contentType, content.ToArray(), tenantInn, timeout.Token);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        finally { slots.Release(); }
    }

    private static async Task<PilotDocumentReadResult> Decode(string fileName, string contentType, byte[] bytes,
        string tenantInn, CancellationToken ct)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!Inn.IsValid(tenantInn)) return new(PilotReadStatus.Rejected, hash, [], "invalid_tenant_inn");
        try { new DocumentPolicy().Validate(new(fileName, contentType, bytes)); }
        catch (DomainException) { return new(PilotReadStatus.Rejected, hash, [], "file_type"); }

        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension is ".csv" or ".txt")
        {
            try
            {
                var format = extension == ".csv" ? AlfaVovremya.Domain.Borrowers.StatementFormat.Csv :
                    AlfaVovremya.Domain.Borrowers.StatementFormat.ClientBankExchange;
                var bank = new StatementParser().ReadPilot(bytes, tenantInn, format, ct);
                var lines = bank.Sources.Select(s => new PilotDocumentPage(s.Line, 1, PilotDocumentRole.Statement,
                    PilotPageMethod.BankExport, s.Text, [new("statement_" + s.Field, s.Text[s.Offset..], s.Line, s.Offset, s.Text[s.Offset..],
                        Bank: new(s.Column, s.Section, s.Record, s.Field))], null)).ToList();
                return new(PilotReadStatus.Complete, hash, lines, null);
            }
            catch (Exception e) when (e is DomainException or OverflowException or FormatException)
            {
                return new(PilotReadStatus.Rejected, hash, [], "Загрузите исходный банковский CSV или полную выгрузку для 1С за нужный период.");
            }
        }

        List<PilotDocumentPage> pages = [];
        Dictionary<int, List<OcrWord>> wordsByPage = [];
        string? issue = null;
        try
        {
            var directory = Directory.CreateTempSubdirectory("pilot-reader-");
            try
            {
                await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "original"), bytes, ct);
                await ReadPages(directory.FullName, contentType.ToLowerInvariant(), bytes, pages, wordsByPage, ct);
            }
            finally { directory.Delete(recursive: true); }
        }
        catch (PilotReadException e) { issue = e.Message; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { issue = "time_limit"; }
        catch (IOException) { issue = "read_failed"; }
        catch (RegexMatchTimeoutException) { issue = "text_complexity"; }
        try { pages = PilotEvidence.Ground(pages, tenantInn); }
        catch (RegexMatchTimeoutException) { return new(PilotReadStatus.Rejected, hash, [], "text_complexity"); }
        pages = pages.Select(p => wordsByPage.TryGetValue(p.PageNumber, out var words)
            ? p with { Facts = p.Facts.Select(f => f with { Region = Bounds(words, f.Start, f.Excerpt.Length) }).ToArray() }
            : p).ToList();
        issue ??= pages.FirstOrDefault(p => p.Issue != null)?.Issue;
        var status = pages.Count == 0 ? PilotReadStatus.Rejected : issue == null ? PilotReadStatus.Complete : PilotReadStatus.Partial;
        return new(status, hash, pages, issue);
    }

    private static async Task ReadPages(string dir, string type, byte[] bytes, List<PilotDocumentPage> pages,
        Dictionary<int, List<OcrWord>> wordsByPage, CancellationToken ct)
    {
        var pdf = type == "application/pdf" ? await PilotPdf.InspectAsync(dir, ct) : null;
        var budget = new PilotReadBudget();
        if (pdf == null) budget.ReserveRaster(PilotImageSize.Pixels(bytes, type == "image/png"));
        var first = 1;
        var role = PilotDocumentRole.Unknown;
        for (var page = 1; page <= (pdf?.Length ?? 1); page++)
        {
            var n = page.ToString(CultureInfo.InvariantCulture);
            var method = PilotPageMethod.None;
            var text = "";
            string? issue = null;
            try
            {
                ct.ThrowIfCancellationRequested();
                var layer = "";
                if (pdf != null)
                {
                    method = PilotPageMethod.TextLayer;
                    layer = await PilotDecoder.RunAsync(dir, "pdftotext",
                        ["-f", n, "-l", n, "-layout", "-nopgbrk", "-enc", "UTF-8", "original", "-"], MaxCharacters * 4 + 4, ct);
                }
                if (layer.Length > budget.RemainingCharacters) throw new PilotReadException("text_limit");
                text = layer;
                if (!Readable(layer) || pdf?[page - 1].HasScan == true)
                {
                    method = PilotPageMethod.Ocr;
                    var input = "original";
                    if (pdf != null)
                    {
                        var dimensions = pdf[page - 1];
                        var pixels = PilotImageSize.CheckedPixels(dimensions.RasterWidth, dimensions.RasterHeight);
                        budget.ReserveRaster(pixels);
                        input = "page.png";
                        await PilotDecoder.RunAsync(dir, "pdftoppm", ["-f", n, "-l", n, "-singlefile", "-gray", "-png",
                            "-scale-to-x", dimensions.RasterWidth.ToString(CultureInfo.InvariantCulture),
                            "-scale-to-y", dimensions.RasterHeight.ToString(CultureInfo.InvariantCulture), "original", "page"], 4096, ct);
                    }
                    var ocr = await OcrAsync(dir, input, ct);
                    text = ocr.Text;
                    wordsByPage[page] = ocr.Words;
                    if (!Readable(text)) issue = "unreadable_page";
                    else if (ocr.Uncertain) issue = "uncertain_ocr";
                    else if (Readable(layer) && !Agree(layer, text, role)) issue = "layer_conflict";
                }
                budget.AcceptText(text.Length);
            }
            catch (PilotReadException e)
            {
                issue = e.Message is "output_limit" && method == PilotPageMethod.TextLayer ? "text_limit" : e.Message;
                text = "";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                issue = "time_limit";
                text = "";
            }
            var heading = PilotEvidence.Heading(text, out var mixed);
            if (mixed) issue = "multiple_headings";
            if (issue != null || heading != PilotDocumentRole.Unknown || role == PilotDocumentRole.Unknown)
            {
                first = page;
                role = issue == null ? heading : PilotDocumentRole.Unknown;
            }
            pages.Add(new(page, first, role, method, text, [], issue ?? (role == PilotDocumentRole.Unknown ? "unknown_role" : null)));
            if (issue is "text_limit" or "total_pixel_limit" or "time_limit")
            {
                for (var rest = page + 1; rest <= (pdf?.Length ?? 1); rest++)
                    pages.Add(new(rest, rest, PilotDocumentRole.Unknown, PilotPageMethod.None, "", [], issue));
                break;
            }
        }
    }

    private static bool Readable(string text) =>
        text.Count(char.IsLetterOrDigit) >= 4 && !text.Contains('\uFFFD') && text.Any(c => c is >= 'А' and <= 'я' or 'Ё' or 'ё');

    private static bool Agree(string layer, string ocr, PilotDocumentRole current)
    {
        var layerRole = PilotEvidence.Heading(layer, out var mixed);
        var visibleRole = PilotEvidence.Heading(ocr, out var otherMixed);
        if (mixed || otherMixed || (layerRole != PilotDocumentRole.Unknown && layerRole != visibleRole)) return false;
        var role = visibleRole != PilotDocumentRole.Unknown ? visibleRole : current;
        var source = PilotEvidence.Extract(new(1, 1, role, PilotPageMethod.TextLayer, layer, [], null));
        var visible = PilotEvidence.Extract(new(1, 1, role, PilotPageMethod.Ocr, ocr, [], null));
        return !source.InvalidBuyer && !source.InvalidPrice && source.Facts.All(f =>
            visible.Facts.Any(v => v.Field == f.Field && string.Equals(f.Value, v.Value, StringComparison.OrdinalIgnoreCase)));
    }

    private sealed record OcrWord(int Start, int End, PilotRegion Box);

    private static PilotRegion? Bounds(List<OcrWord> words, int start, int length)
    {
        int low = 0, high = words.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (words[middle].End <= start) low = middle + 1; else high = middle;
        }
        int end = start + length;
        if (low == words.Count || words[low].Start >= end) return null;
        var first = words[low].Box;
        int left = first.X, top = first.Y, right = left + first.Width, bottom = top + first.Height;
        for (int i = low + 1; i < words.Count && words[i].Start < end; i++)
        {
            var box = words[i].Box;
            left = Math.Min(left, box.X);
            top = Math.Min(top, box.Y);
            right = Math.Max(right, box.X + box.Width);
            bottom = Math.Max(bottom, box.Y + box.Height);
        }
        return new(left, top, right - left, bottom - top, first.RasterWidth, first.RasterHeight);
    }

    private static async Task<(string Text, bool Uncertain, List<OcrWord> Words)> OcrAsync(string dir, string input, CancellationToken ct)
    {
        var tsv = await PilotDecoder.RunAsync(dir, "tesseract", [input, "stdout", "-l", "rus", "--psm", "6", "tsv"], 4_000_000, ct);
        var text = new StringBuilder();
        string? lastLine = null;
        var uncertain = false;
        List<OcrWord> words = [];
        int rasterWidth = 0, rasterHeight = 0;
        using var rows = new StringReader(tsv);
        while (rows.ReadLine() is { } row)
        {
            var fields = row.Split('\t', 12);
            if (fields.Length == 12 && fields[0] == "1")
            {
                int.TryParse(fields[8], NumberStyles.None, CultureInfo.InvariantCulture, out rasterWidth);
                int.TryParse(fields[9], NumberStyles.None, CultureInfo.InvariantCulture, out rasterHeight);
                continue;
            }
            if (fields.Length != 12 || fields[0] != "5" || fields[11].Length == 0) continue;
            var line = string.Join('/', fields, 1, 4);
            if (lastLine != null) text.Append(lastLine == line ? ' ' : '\n');
            var start = text.Length;
            text.Append(fields[11]);
            if (!int.TryParse(fields[6], NumberStyles.None, CultureInfo.InvariantCulture, out var x) ||
                !int.TryParse(fields[7], NumberStyles.None, CultureInfo.InvariantCulture, out var y) ||
                !int.TryParse(fields[8], NumberStyles.None, CultureInfo.InvariantCulture, out var width) ||
                !int.TryParse(fields[9], NumberStyles.None, CultureInfo.InvariantCulture, out var height) ||
                width <= 0 || height <= 0 || x > rasterWidth - width || y > rasterHeight - height)
                throw new PilotReadException("invalid_ocr_geometry");
            words.Add(new(start, text.Length, new(x, y, width, height, rasterWidth, rasterHeight)));
            if (text.Length > MaxCharacters) throw new PilotReadException("text_limit");
            lastLine = line;
            uncertain |= !double.TryParse(fields[10], CultureInfo.InvariantCulture, out var confidence) || confidence < 50;
        }
        return (text.ToString(), uncertain, words);
    }
}
