using System.Globalization;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Collection;

public static class CollectionDocuments
{
    public static CollectionAttachment FromReader(PilotDocumentReadResult read, string inn, string hash,
        Guid id, string name, long size, DateTimeOffset now)
    {
        if (read.Status == PilotReadStatus.Rejected)
            throw new DomainException("Файл не принят: " + read.Issue);
        if (!hash.Equals(read.ContentSha256, StringComparison.OrdinalIgnoreCase))
            throw new DomainException("Не удалось сверить оригинал документа");
        var pages = read.Pages;
        var sections = pages.Select(p => (p.FirstPage, p.Role)).Distinct().ToList();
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
                evidence.Add(new(fact.Field, fact.Value, id, fact.PageNumber, fact.Excerpt));
            }
        }

        string? Single(string field)
        {
            var values = evidence.Where(e => e.Field == field).Select(e => e.Value).Distinct().Take(2).ToList();
            return values.Count == 1 ? values[0] : null;
        }
        var buyer = Single(PilotDocumentFields.BuyerInn);
        var item = Single(PilotDocumentFields.Item);
        var amount = Single(role == PilotDocumentRole.Invoice ? PilotDocumentFields.InvoiceTotal : PilotDocumentFields.ContractPrice);
        complete &= buyer == inn && Inn.IsValid(buyer) && item is not null &&
            (item.Contains("станок", StringComparison.OrdinalIgnoreCase) || item.Contains("станк", StringComparison.OrdinalIgnoreCase)) &&
            Single(PilotDocumentFields.Currency) == "RUB" &&
            long.TryParse(amount, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and <= 100_000_000_000_000;
        if (buyer != inn || role == PilotDocumentRole.Unknown) evidence.Clear();
        var doc = new CollectionDocument(id, name, role.ToString().ToLowerInvariant(), complete ? "complete" : "partial",
            pages.Select(p => new CollectionPage(p.PageNumber, p.Method.ToString(), p.Issue)).ToList());
        return new(doc, hash, size, now, evidence);
    }
}
