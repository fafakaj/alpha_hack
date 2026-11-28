using System.Globalization;
using System.Text.RegularExpressions;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Collection;

public static partial class CollectionDocuments
{
    [GeneratedRegex(@"^\s*(?:(?:токарный|фрезерный|сверлильный|шлифовальный|лазерный|универсальный|металлорежущий|деревообрабатывающий)\s+)*станок\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MachineTool();
    public static CollectionAttachment FromReader(PilotDocumentReadResult read, string inn, string hash,
        Guid id, string name, long size, DateTimeOffset now)
    {
        if (read.Status == PilotReadStatus.Rejected)
            throw new DomainException("Файл не принят: " + (string.IsNullOrEmpty(read.NextStep) ? read.Issue : read.NextStep));
        if (!hash.Equals(read.ContentSha256, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("Не удалось сверить оригинал документа");
        var pages = read.Pages;
        var sections = pages.Select(p => (p.FirstPage, p.Role)).Distinct().ToList();
        if (read.Status == PilotReadStatus.Complete && sections.Count == 2 && sections[0].FirstPage != sections[1].FirstPage &&
            sections.Select(s => s.Role).ToHashSet().SetEquals([PilotDocumentRole.Invoice, PilotDocumentRole.Contract]))
        {
            var parts = pages.GroupBy(p => p.FirstPage).Select(group => FromReader(
                read with { Pages = group.ToList() }, inn, hash, id, name, size, now)).ToArray();
            if (parts.All(p => p.Document.Status == "complete"))
            {
                var ranges = parts.Select(p => new CollectionSection(p.Document.Role,
                    p.Document.Pages.Min(page => page.Page), p.Document.Pages.Max(page => page.Page))).ToArray();
                return new(new(id, name, "bundle", "complete", parts.SelectMany(p => p.Document.Pages).ToList(), ranges),
                    hash, size, now, parts.SelectMany(p => p.Evidence).ToList());
            }
        }
        var role = sections.Count == 1 ? sections[0].Role : PilotDocumentRole.Unknown;
        var evidence = new List<CollectionEvidence>();
        var complete = read.Status == PilotReadStatus.Complete && pages.Count > 0 &&
            pages.All(p => p.Issue == null && p.Method != PilotPageMethod.None) && role != PilotDocumentRole.Unknown;
        foreach (var page in pages)
        {
            foreach (var fact in page.Facts)
            {
                if (fact.PageNumber != page.PageNumber || fact.Start < 0 || string.IsNullOrWhiteSpace(fact.Excerpt) ||
                    fact.Start > page.Text.Length || !page.Text.AsSpan(fact.Start).StartsWith(fact.Excerpt, StringComparison.Ordinal))
                {
                    complete = false;
                    continue;
                }
                evidence.Add(new(fact.Field, fact.Value, id, fact.PageNumber, fact.Excerpt, fact.Start, page.Method == PilotPageMethod.Ocr ? fact.Region : null,
                    page.Method == PilotPageMethod.BankExport ? fact.Bank : null));
            }
        }

        if (role == PilotDocumentRole.Statement)
        {
            var statement = new CollectionDocument(id, name, "statement", complete ? "complete" : "partial",
                pages.Select(p => new CollectionPage(p.PageNumber, p.Method.ToString(), p.Issue)).ToList());
            return new(statement, hash, size, now, evidence);
        }

        string? Single(string field)
        {
            var values = evidence.Where(e => e.Field == field).Select(e => e.Value).Distinct().Take(2).ToList();
            return values.Count == 1 ? values[0] : null;
        }
        var buyer = Single(PilotDocumentFields.BuyerInn);
        var item = Single(PilotDocumentFields.Item);
        var amount = Single(role == PilotDocumentRole.Invoice ? PilotDocumentFields.InvoiceTotal : PilotDocumentFields.ContractPrice);
        complete &= buyer == inn && Inn.IsValid(buyer) && item is not null && MachineTool().IsMatch(item) &&
            Single(PilotDocumentFields.Currency) == "RUB" &&
            long.TryParse(amount, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and <= 100_000_000_000_000;
        if (buyer != inn || role == PilotDocumentRole.Unknown) evidence.Clear();
        var doc = new CollectionDocument(id, name, role.ToString().ToLowerInvariant(), complete ? "complete" : "partial",
            pages.Select(p => new CollectionPage(p.PageNumber, p.Method.ToString(), p.Issue)).ToList());
        return new(doc, hash, size, now, evidence);
    }
}
