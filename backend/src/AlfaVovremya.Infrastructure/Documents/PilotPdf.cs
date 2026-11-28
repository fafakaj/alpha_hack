using System.Globalization;
using System.Text.RegularExpressions;

namespace AlfaVovremya.Infrastructure.Documents;

internal sealed record PilotPdfPage(int RasterWidth, int RasterHeight, bool HasScan);

internal static class PilotPdf
{
    private static readonly Regex Size = new(@"^Page\s+(\d+) size:\s+([\d.]+) x ([\d.]+) pts", RegexOptions.Multiline);

    public static async Task<PilotPdfPage[]> InspectAsync(string dir, CancellationToken ct)
    {
        var info = await PilotDecoder.RunAsync(dir, "pdfinfo", ["-f", "1", "-l", "20", "original"], 64_000, ct);
        if (Regex.IsMatch(info, @"^Encrypted:\s+yes", RegexOptions.Multiline))
            throw new PilotReadException("encrypted_pdf");
        if (!int.TryParse(Regex.Match(info, @"^Pages:\s+(\d+)", RegexOptions.Multiline).Groups[1].Value, out var count)
            || count == 0) throw new PilotReadException("invalid_pdf");
        if (count > 20) throw new PilotReadException("page_limit");
        if (!Regex.IsMatch(info, @"^JavaScript:\s+no\s*$", RegexOptions.Multiline) ||
            !Regex.IsMatch(info, @"^Form:\s+none\s*$", RegexOptions.Multiline))
            throw new PilotReadException("active_pdf");
        var attachments = await PilotDecoder.RunAsync(dir, "pdfdetach", ["-list", "original"], 8192, ct);
        if (attachments.Trim() != "0 embedded files") throw new PilotReadException("embedded_files");
        var links = await PilotDecoder.RunAsync(dir, "pdfinfo", ["-url", "original"], 8192, ct);
        if (links.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length > 1)
            throw new PilotReadException("external_link");
        var sizes = Size.Matches(info);
        if (sizes.Count != count) throw new PilotReadException("invalid_pdf");

        var images = await PilotDecoder.RunAsync(dir, "pdfimages", ["-list", "original"], 128_000, ct);
        var imagePixels = new long[count];
        foreach (var line in images.Split('\n'))
        {
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 0 || !int.TryParse(fields[0], out var page)) continue;
            if (page < 1 || page > count || fields.Length < 5 || !long.TryParse(fields[3], out var w)
                || !long.TryParse(fields[4], out var h)) throw new PilotReadException("invalid_pdf");
            var pixels = PilotImageSize.CheckedPixels(w, h);
            if (fields[2] == "image") imagePixels[page - 1] += pixels;
            if (imagePixels[page - 1] > 12_000_000) throw new PilotReadException("page_pixel_limit");
        }
        return sizes.Select((m, i) =>
        {
            static int Raster(string points)
            {
                if (!double.TryParse(points, CultureInfo.InvariantCulture, out var n) || n <= 0 || n > 5_760_000)
                    throw new PilotReadException("page_pixel_limit");
                return (int)Math.Ceiling(n * 150 / 72);
            }
            return new PilotPdfPage(Raster(m.Groups[2].Value), Raster(m.Groups[3].Value), imagePixels[i] > 0);
        }).ToArray();
    }
}
