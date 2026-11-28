using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using AlfaVovremya.Application.Collection;
using AlfaVovremya.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

public class CollectionSourceTests
{
    [Fact]
    public async Task Synthetic_invoice_and_contract_share_one_original_and_keep_distinct_pages()
    {
        const string inn = "7710123458";
        var ct = TestContext.Current.CancellationToken;
        var now = new DateTimeOffset(2026, 10, 20, 10, 0, 0, TimeSpan.Zero);
        var bytes = await File.ReadAllBytesAsync(Fixture(), ct);
        using var provider = new ServiceCollection().AddPilotDocumentReader().BuildServiceProvider();
        var result = await provider.GetRequiredService<IPilotDocumentReader>().ReadAsync("поставка.pdf", "application/pdf", bytes, inn, ct);
        var source = Guid.NewGuid();
        var attachment = CollectionDocuments.FromReader(result, inn, Convert.ToHexStringLower(SHA256.HashData(bytes)), source, "поставка.pdf", bytes.Length, now);
        var d = new CollectionDossier { Id = Guid.NewGuid(), CompanyInn = inn, MandateId = Guid.NewGuid(), AgentId = "agent-1",
            CollectionYear = 2026, Version = 2, RegistryStatus = "found", Registry = new(inn, "ООО Северный цех", "ООО", "000", "28", "Демо-ЕГРЮЛ", "У-01/2026", now) };
        d.Apply(new("Нужны 4 млн на станок. Счёт прикрепил, договор завтра пришлю.", null, null, null, null), Guid.NewGuid(), now);
        d.Files.Add(attachment);
        d.Evaluate(now, true);
        Assert.Equal(2, d.OpenItems.Count);
        Assert.Equal(4_200_000, d.Price);
        Assert.Equal(200_000, d.Difference);
        d.Apply(new("На 36 месяцев, 200 тысяч добавим сами.", null, null, null, null), Guid.NewGuid(), now);
        d.Evaluate(now, true);
        Assert.Equal("awaitingConfirmation", d.Status);
        var card = d.Card();
        Assert.Single(card.Documents);
        var price = Assert.Single(card.Evidence, e => e.Field == PilotDocumentFields.ContractPrice);
        var page = Assert.Single(result.Pages, p => p.PageNumber == price.Page);
        Assert.Equal(price.Quote, page.Text.Substring(price.Start!.Value, price.Quote.Length));
        var region = Assert.IsType<PilotRegion>(price.Region);
        Assert.InRange(region.X, 0, region.RasterWidth - region.Width);
        Assert.InRange(region.Y, 0, region.RasterHeight - region.Height);
        Assert.True(region.Width > 0 && region.Height > 0);
        Assert.Contains(card.Evidence, e => e.SourceId == source && e.Page == 1 && e.Field == PilotDocumentFields.InvoiceTotal);
        Assert.Contains(card.Evidence, e => e.SourceId == source && e.Page == 2 && e.Field == PilotDocumentFields.ContractPrice);
    }

    private static string Fixture([CallerFilePath] string caller = "") =>
        Path.Combine(Path.GetDirectoryName(caller)!, "Fixtures", "pilot-invoice-contract.pdf.fixture");
}
