using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Collection;
using AlfaVovremya.Infrastructure;
using AlfaVovremya.Infrastructure.Documents;
using Microsoft.Extensions.DependencyInjection;
using static AlfaVovremya.Application.Collection.PilotDocumentFields;

namespace AlfaVovremya.Integration.Tests;

public sealed class PilotDocumentReaderTests
{
    private const string Tenant = "7710123458";
    private static readonly string[] Invoice = ["Счёт на оплату № 1", "Поставщик: ООО Восток",
        "ИНН поставщика: 7704301663", "Покупатель: ООО Маяк", "ИНН покупателя: " + Tenant,
        "Предмет: станок СТ-4", "Итого: 4 200 000,00 руб."];

    private static Task<PilotDocumentReadResult> Read(byte[] bytes, string name = "file.pdf", string mime = "application/pdf") =>
        ReadWithToken(bytes, name, mime, TestContext.Current.CancellationToken);

    private static async Task<PilotDocumentReadResult> ReadWithToken(byte[] bytes, string name, string mime, CancellationToken ct)
    {
        using var services = new ServiceCollection().AddPilotDocumentReader().BuildServiceProvider();
        return await services.GetRequiredService<IPilotDocumentReader>().ReadAsync(name, mime, bytes, Tenant, ct);
    }

    private static string Fixture([CallerFilePath] string path = "") =>
        Path.Combine(Path.GetDirectoryName(path)!, "Fixtures", "pilot-invoice-contract.pdf.fixture");

    private static void CheckFacts(PilotDocumentPage page, string amountField, string buyer = "ООО Северный цех")
    {
        Assert.Equal(Tenant, Assert.Single(page.Facts, f => f.Field == BuyerInn).Value);
        Assert.Equal(buyer, Assert.Single(page.Facts, f => f.Field == BuyerName).Value);
        Assert.Equal("станок СТ-4", Assert.Single(page.Facts, f => f.Field == Item).Value);
        Assert.Equal("420000000", Assert.Single(page.Facts, f => f.Field == amountField).Value);
        Assert.Equal("RUB", Assert.Single(page.Facts, f => f.Field == Currency).Value);
        Assert.All(page.Facts, f =>
        {
            Assert.Equal(page.PageNumber, f.PageNumber);
            Assert.Equal(f.Excerpt, page.Text.Substring(f.Start, f.Excerpt.Length));
        });
    }

    [Fact]
    public async Task MixedPdfReadsInvoiceLayerAndScannedContract()
    {
        var bytes = await File.ReadAllBytesAsync(Fixture(), TestContext.Current.CancellationToken);
        var result = await Read(bytes);
        Assert.Equal(PilotReadStatus.Complete, result.Status);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), result.ContentSha256);
        Assert.Collection(result.Pages,
            p => { Assert.Equal((1, PilotDocumentRole.Invoice, PilotPageMethod.TextLayer), (p.FirstPage, p.Role, p.Method)); CheckFacts(p, InvoiceTotal); },
            p => { Assert.Equal((2, PilotDocumentRole.Contract, PilotPageMethod.Ocr), (p.FirstPage, p.Role, p.Method)); CheckFacts(p, ContractPrice); });
    }

    [Theory]
    [InlineData("png", "image/png")]
    [InlineData("jpeg", "image/jpeg")]
    public async Task StandalonePhotoUsesLocalOcr(string extension, string mime)
    {
        var dir = Directory.CreateTempSubdirectory("pilot-photo-test-");
        try
        {
            var prefix = Path.Combine(dir.FullName, "contract");
            var args = new ProcessStartInfo("pdftoppm") { UseShellExecute = false };
            foreach (var arg in new[] { "-f", "2", "-l", "2", "-singlefile", "-r", "150", "-" + extension, Fixture(), prefix })
                args.ArgumentList.Add(arg);
            using var converter = Process.Start(args)!;
            await converter.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, converter.ExitCode);
            var bytes = await File.ReadAllBytesAsync(prefix + (extension == "jpeg" ? ".jpg" : ".png"), TestContext.Current.CancellationToken);
            var result = await Read(bytes, "Счёт." + extension, mime);
            Assert.Null(result.Issue);
            var page = Assert.Single(result.Pages);
            Assert.Equal((PilotPageMethod.Ocr, PilotDocumentRole.Contract), (page.Method, page.Role));
            CheckFacts(page, ContractPrice);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task FilenameDoesNotDetermineRoleOrIdentity()
    {
        var bytes = Pdf(Invoice);
        var first = await Read(bytes, "договор.pdf");
        var renamed = await Read(bytes, "новый.pdf");
        Assert.Null(first.Issue);
        Assert.Equal(first.ContentSha256, renamed.ContentSha256);
        Assert.Equal(PilotDocumentRole.Invoice, Assert.Single(renamed.Pages).Role);
    }

    [Theory]
    [InlineData("ИНН поставщика: 7710123458", "missing_buyer")]
    [InlineData("ИНН покупателя: 7704301663", "foreign_buyer")]
    [InlineData("ИНН покупателя: 7710123457", "ambiguous_buyer")]
    public async Task RequiresVerifiedInnInBuyerRole(string buyerLine, string issue)
    {
        var lines = Invoice.ToArray();
        lines[4] = buyerLine;
        var result = await Read(Pdf(lines));
        Assert.Equal(PilotReadStatus.Partial, result.Status);
        var page = Assert.Single(result.Pages);
        Assert.Equal(issue, page.Issue);
        Assert.Empty(page.Facts);
    }

    [Fact]
    public async Task ConflictingBuyerOnContinuationCannotConfirmEarlierPrice()
    {
        var result = await Read(Pdf(Invoice, ["ИНН покупателя: 7704301663"]));
        Assert.Equal("ambiguous_buyer", result.Issue);
        Assert.All(result.Pages, page => { Assert.Empty(page.Facts); Assert.Empty(page.Text); });
    }

    [Fact]
    public async Task DifferentBuyerBranchesCannotConfirmASingleBuyer()
    {
        var result = await Read(Pdf([.. Invoice[..5], "КПП: 771001001", .. Invoice[5..]],
            ["КПП покупателя: 771002001"]));
        Assert.Equal("ambiguous_buyer", result.Issue);
        Assert.All(result.Pages, p => Assert.Empty(p.Facts));
    }

    [Fact]
    public async Task HeadingCannotReassignEarlierBuyerToANewContract()
    {
        var result = await Read(Pdf(Invoice, ["ИНН покупателя: " + Tenant, "Договор поставки № 2",
            "Предмет: станок СТ-4", "Цена договора: 400 руб."]));
        Assert.Equal(PilotReadStatus.Partial, result.Status);
        Assert.Equal("multiple_headings", result.Pages[1].Issue);
        Assert.Empty(result.Pages[1].Facts);
    }

    [Fact]
    public async Task ContinuationPriceRetainsItsOriginalPageAndExcerpt()
    {
        var result = await Read(Pdf(Invoice[..^1], [Invoice[^1]]));
        Assert.Null(result.Issue);
        var p = result.Pages[1];
        Assert.Equal(1, p.FirstPage);
        var price = Assert.Single(p.Facts, f => f.Field == InvoiceTotal);
        Assert.Equal((2, Invoice[^1]), (price.PageNumber, p.Text.Substring(price.Start, price.Excerpt.Length)));
    }

    [Theory]
    [InlineData("Итого: 0,00 руб.")]
    [InlineData("Итого -100 руб.")]
    [InlineData("Итого: 1,001 руб.")]
    [InlineData("Итого: 123456789123456789123 руб.")]
    [InlineData("Итого: 200")]
    public async Task InexactOrUnlabelledMoneyRemainsOpen(string amount)
    {
        var result = await Read(Pdf([.. Invoice[..^1], amount]));
        Assert.Equal(PilotReadStatus.Partial, result.Status);
        Assert.DoesNotContain(result.Pages[0].Facts, f => f.Field == InvoiceTotal);
    }

    [Fact]
    public async Task ForeignSectionCannotSupplyFactsForAnotherSection()
    {
        var result = await Read(Pdf(Invoice, ["Договор поставки", "ИНН покупателя: 7704301663",
            "Предмет: станок АБ-8", "Цена договора: 900 USD"]));
        Assert.Equal(PilotReadStatus.Partial, result.Status);
        CheckFacts(result.Pages[0], InvoiceTotal, "ООО Маяк");
        Assert.Equal(2, result.Pages[1].FirstPage);
        Assert.Equal("foreign_buyer", result.Pages[1].Issue);
        Assert.Empty(result.Pages[1].Facts);
    }

    [Fact]
    public async Task BlankPageHasExplicitCoverageAndDoesNotInheritFields()
    {
        var result = await Read(Pdf(Invoice, []));
        Assert.Equal(PilotReadStatus.Partial, result.Status);
        CheckFacts(result.Pages[0], InvoiceTotal, "ООО Маяк");
        Assert.Equal("unreadable_page", result.Pages[1].Issue);
        Assert.Empty(result.Pages[1].Facts);
    }

    [Fact]
    public async Task PageCountCheckedBeforeExtraction()
    {
        Assert.Equal(20, (await Read(Pdf(Enumerable.Repeat(Invoice, 20).ToArray()))).Pages.Count);
        var result = await Read(Pdf(Enumerable.Repeat(Invoice, 21).ToArray()));
        Assert.Equal("page_limit", result.Issue);
        Assert.Empty(result.Pages);
    }

    [Fact]
    public async Task SizeIsCheckedOnActualBytesAndExactLimitIsAllowed()
    {
        var bytes = Pdf(Invoice);
        Array.Resize(ref bytes, (int)DocumentPolicy.MaxSizeBytes);
        // Пробелы перед startxref не меняют смещения объектов.
        var original = Pdf(Invoice);
        var eof = Encoding.ASCII.GetString(original).LastIndexOf("startxref", StringComparison.Ordinal);
        Array.Fill(bytes, (byte)' ', eof, bytes.Length - eof);
        original.AsSpan(eof).CopyTo(bytes.AsSpan(bytes.Length - (original.Length - eof)));
        Assert.Equal(PilotReadStatus.Complete, (await Read(bytes)).Status);
        Assert.Equal("file_size", (await Read(new byte[bytes.Length + 1])).Issue);
        Assert.Equal("file_size", (await Read([])).Issue);
    }

    [Fact]
    public async Task RejectsTypeMismatchAndUnreadablePdf()
    {
        Assert.Equal("file_type", (await Read(Pdf(Invoice), "photo.png", "image/png")).Issue);
        Assert.Equal("file_type", (await Read(Pdf(Invoice), "file.pdf", "image/png")).Issue);
        var result = await Read("%PDF-1.4\n"u8.ToArray());
        Assert.Equal(PilotReadStatus.Rejected, result.Status);
        Assert.Empty(result.Pages);
    }

    [Fact]
    public async Task CancellationIsPropagated()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReadWithToken(Pdf(Invoice), "file.pdf", "application/pdf", cancelled.Token));
    }

    [Fact]
    public void BudgetsAcceptTheLastCharacterAndPixel()
    {
        var budget = new PilotReadBudget();
        budget.AcceptText(49_999);
        budget.AcceptText(1);
        Assert.Equal("text_limit", Assert.Throws<PilotReadException>(() => budget.AcceptText(1)).Message);
        var pixels = PilotImageSize.CheckedPixels(4000, 3000);
        Assert.Equal(12_000_000L, pixels);
        Assert.Equal("page_pixel_limit", Assert.Throws<PilotReadException>(() => PilotImageSize.CheckedPixels(12_000_001, 1)).Message);
        for (var i = 0; i < 3; i++) budget.ReserveRaster(pixels);
        budget.ReserveRaster(4_000_000);
        Assert.Equal("total_pixel_limit", Assert.Throws<PilotReadException>(() => budget.ReserveRaster(1)).Message);
    }

    // Минимальный текстовый PDF с настоящей таблицей смещений и кириллической кодировкой.
    internal static byte[] Pdf(params string[][] pages)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(1251);
        var glyphs = string.Join(" ", pages.SelectMany(p => p).SelectMany(s => s).Distinct().Where(c => c > 127)
            .Select(c => $"{encoding.GetBytes(c.ToString())[0]} /uni{(int)c:X4}"));
        var kids = string.Join(' ', pages.Select((_, i) => $"{4 + i * 2} 0 R"));
        List<string> objects = ["<< /Type /Catalog /Pages 2 0 R >>", $"<< /Type /Pages /Kids [{kids}] /Count {pages.Length} >>",
            $"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /FirstChar 0 /LastChar 255 /Widths [{string.Join(' ', Enumerable.Repeat(600, 256))}] /Encoding << /BaseEncoding /WinAnsiEncoding /Differences [{glyphs}] >> >>"];
        foreach (var lines in pages)
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 800 600] /Resources << /Font << /F1 3 0 R >> >> /Contents {objects.Count + 2} 0 R >>");
            var content = "BT /F1 12 Tf 10 570 Td 20 TL " + string.Join(" ", lines.Select(line =>
                "<" + Convert.ToHexString(encoding.GetBytes(line)) + "> Tj T*")) + " ET";
            objects.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }
        var pdf = new StringBuilder("%PDF-1.4\n");
        var entries = new List<string> { "0000000000 65535 f " };
        foreach (var obj in objects)
        {
            entries.Add(pdf.Length.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n ");
            pdf.Append($"{entries.Count - 1} 0 obj\n{obj}\nendobj\n");
        }
        var start = pdf.Length;
        pdf.Append($"xref\n0 {entries.Count}\n{string.Join('\n', entries)}\ntrailer\n<< /Size {entries.Count} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
