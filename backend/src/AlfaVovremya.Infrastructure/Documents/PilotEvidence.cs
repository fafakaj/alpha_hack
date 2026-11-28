using System.Globalization;
using System.Text.RegularExpressions;
using AlfaVovremya.Application.Collection;
using AlfaVovremya.Domain.Common;
using static AlfaVovremya.Application.Collection.PilotDocumentFields;

namespace AlfaVovremya.Infrastructure.Documents;

internal static class PilotEvidence
{
    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    private static readonly Regex Title = Pattern(@"^\s*(?<kind>сч[её]т|договор)(?=\s|№|$)(?:\s+(?:на\s+оплату|поставки|купли-продажи|купли\s+продажи))?(?:\s*(?:№|N|от\b|\d).*)?\s*$");
    private static readonly Regex Clauses = Pattern(@"(?:(?!\.\s+(?:Покупатель|Предмет|Итого|Цена договора)\b)[^;\r\n])+");
    private static readonly Regex SellerInnLine = Pattern(@"^(?:ИНН\s+(?:поставщика|продавца)\s*[:№]?\s*|(?:поставщик|продавец)\s*:\s*(?:[^,;]+,\s*)?ИНН\s*[:№]?\s*)(?<inn>[0-9]{10,12})[., ]*$");
    private static readonly Regex BuyerLabel = Pattern(@"^(?:покупател[ьи]|заказчик|ИНН\s+(?:покупателя|заказчика))\b");
    private static readonly Regex BuyerLine = Pattern(@"^(?:покупатель|заказчик)\s*[:\-]?\s*(?:(?<name>(?:ООО|АО|ПАО|ИП)\s+[^,();]{1,160}?))?(?:[, (]*\s*ИНН\s*[:№]?\s*(?<inn>[0-9]{10,12})(?:[\s,/]+КПП\s*[:№]?\s*(?<kpp>[0-9]{9}))?\)?)?[., ]*$");
    private static readonly Regex BuyerInnLine = Pattern(@"^ИНН\s+(?:покупателя|заказчика)\s*[:№]?\s*(?<inn>[0-9]{10,12})(?:[\s,/]+КПП\s*[:№]?\s*(?<kpp>[0-9]{9}))?[., ]*$");
    private static readonly Regex BareInn = Pattern(@"^ИНН\s*[:№]?\s*(?<inn>[0-9]{10,12})(?:[\s,/]+КПП\s*[:№]?\s*(?<kpp>[0-9]{9}))?[., ]*$");
    private static readonly Regex BuyerBranch = Pattern(@"^КПП\s+(?:покупателя|заказчика)\s*:?\s*(?<kpp>[0-9]{9})\.?$");
    private static readonly Regex BareBranch = Pattern(@"^КПП\s*:?\s*(?<kpp>[0-9]{9})\.?$");
    private static readonly Regex Asset = Pattern(@"^(?:Предмет(?:\s+договора)?|Наименование(?:\s+товара)?|Товар|Оборудование)\s*[:\-]\s*(?<item>[^;]{2,180}?)\.?$");
    private static readonly Regex Amount = Pattern(@"^(?<label>Итого(?:\s+к\s+оплате)?|Всего\s+к\s+оплате|К\s+оплате|(?:Цена|Стоимость|Сумма)\s+договора)\s*:?\s*(?<sum>(?:[0-9]{1,3}(?:[ \u00a0\u202f][0-9]{3})+|[0-9]+)(?:[,.][0-9]{1,2})?)\s*(?<currency>₽|руб(?:лей|ля|ль)?\.?|RUB|USD|EUR)\.?$");
    private static readonly Regex MoneyLabel = Pattern(@"^(?:Итого(?:\s+к\s+оплате)?|Всего\s+к\s+оплате|К\s+оплате|(?:Цена|Стоимость|Сумма)\s+договора)\b");
    private static readonly Regex OtherParty = Pattern(@"\b(?:поставщик|продавец|поручитель|ИНН|покупатель|КПП)\b");
    private static readonly Regex UnitCount = Pattern(@"^(?:количество|кол-во)\s*[:–-]?\s*(?<value>[1-9][0-9]{0,5})\s*(?:штук[аи]?|шт\.?)?$");
    private static readonly Regex Tax = Pattern(@"^(?<mode>без НДС|в том числе НДС|включая НДС|НДС сверху|НДС)\s*[:–-]?\s*(?<rate>[0-9]{1,2}\s*%)?\.?$");

    public static PilotDocumentRole Heading(string text, out bool mixed)
    {
        var lines = text.Split('\n');
        var titles = lines.Select((line, i) => (Match: Title.Match(line), Index: i)).Where(t => t.Match.Success).ToList();
        // Реквизиты перед следующим заголовком нельзя приписать следующему документу.
        mixed = titles.Count > 1 || (titles.Count == 1 && lines.Take(titles[0].Index).Select(l => l.Trim())
            .Any(l => BuyerLabel.IsMatch(l) || Asset.IsMatch(l) || MoneyLabel.IsMatch(l)));
        if (titles.Count != 1) return PilotDocumentRole.Unknown;
        return titles[0].Match.Groups["kind"].Value.StartsWith("д", StringComparison.OrdinalIgnoreCase)
            ? PilotDocumentRole.Contract : PilotDocumentRole.Invoice;
    }

    internal sealed record Candidates(List<PilotDocumentFact> Facts, List<string> Branches, bool InvalidBuyer, bool InvalidPrice);

    public static Candidates Extract(PilotDocumentPage page)
    {
        List<PilotDocumentFact> facts = [];
        List<string> branches = [];
        var invalidBuyer = false;
        var invalidPrice = false;
        int? previousBuyer = null;
        var afterBuyerInn = false;
        foreach (Match clause in Clauses.Matches(page.Text))
        {
            var line = clause.Value.Trim();
            if (line.Length == 0) continue;
            var start = clause.Index + clause.Value.Length - clause.Value.TrimStart().Length;
            if (SellerInnLine.Match(line) is { Success: true } seller)
                Add(SellerInn, seller.Groups["inn"].Value);
            var buyer = BuyerInnLine.Match(line);
            if (!buyer.Success) buyer = BuyerLine.Match(line);
            var buyerStart = start;
            var branch = BuyerBranch.Match(line);
            if (!branch.Success && afterBuyerInn) branch = BareBranch.Match(line);
            if (branch.Success)
            {
                branches.Add(branch.Groups["kpp"].Value);
                Add(BuyerKpp, branch.Groups["kpp"].Value);
            }
            afterBuyerInn = false;
            if (!buyer.Success && previousBuyer is int previous)
            {
                buyer = BareInn.Match(line);
                if (buyer.Success) buyerStart = previous;
            }
            previousBuyer = null;
            if (buyer.Success)
            {
                var name = buyer.Groups["name"].Value;
                var inn = buyer.Groups["inn"].Value;
                if (OtherParty.IsMatch(name) || (inn.Length == 0 && name.Length == 0)) invalidBuyer = true;
                if (name.Length != 0) Add(BuyerName, name);
                if (inn.Length != 0)
                {
                    afterBuyerInn = true;
                    facts.Add(new(BuyerInn, inn, page.PageNumber, buyerStart, page.Text[buyerStart..(start + line.Length)]));
                    if (!Inn.IsValid(inn)) invalidBuyer = true;
                }
                else previousBuyer = buyerStart;
                if (buyer.Groups["kpp"].Success)
                {
                    branches.Add(buyer.Groups["kpp"].Value);
                    Add(BuyerKpp, buyer.Groups["kpp"].Value);
                }
            }
            else if (BuyerLabel.IsMatch(line)) invalidBuyer = true;

            if (Asset.Match(line) is { Success: true } asset) Add(Item, asset.Groups["item"].Value);
            if (line.StartsWith("количество", StringComparison.OrdinalIgnoreCase) || line.StartsWith("кол-во", StringComparison.OrdinalIgnoreCase))
            {
                if (UnitCount.Match(line) is { Success: true } count) Add(Quantity, count.Groups["value"].Value);
                else invalidPrice = true;
            }
            if (line.Contains("НДС", StringComparison.OrdinalIgnoreCase))
            {
                if (Tax.Match(line) is { Success: true } tax)
                {
                    var mode = tax.Groups["mode"].Value.ToLowerInvariant();
                    if (mode == "включая ндс") mode = "в том числе ндс";
                    Add(VatTerms, (mode + " " + tax.Groups["rate"].Value.Replace(" ", "")).TrimEnd());
                }
                else invalidPrice = true;
            }
            if (MoneyLabel.IsMatch(line))
            {
                var money = Amount.Match(line);
                var contractLabel = line.Contains("договора", StringComparison.OrdinalIgnoreCase);
                if (contractLabel == (page.Role == PilotDocumentRole.Contract))
                {
                    var numeric = string.Concat(money.Groups["sum"].Value.Where(c => !char.IsWhiteSpace(c))).Replace(',', '.');
                    if (money.Success && decimal.TryParse(numeric, NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture, out var value) && value > 0 && value <= long.MaxValue / 100m)
                    {
                        Add(contractLabel ? ContractPrice : InvoiceTotal, ((long)(value * 100)).ToString(CultureInfo.InvariantCulture));
                        var currency = money.Groups["currency"].Value.ToUpperInvariant();
                        Add(Currency, currency is "USD" or "EUR" ? currency : "RUB");
                    }
                    else invalidPrice = true;
                }
            }
            void Add(string field, string value) => facts.Add(new(field, value, page.PageNumber, start, line));
        }
        return new(facts, branches, invalidBuyer, invalidPrice);
    }

    public static List<PilotDocumentPage> Ground(List<PilotDocumentPage> pages, string tenantInn)
    {
        List<PilotDocumentPage> result = [];
        foreach (var section in pages.GroupBy(p => p.FirstPage))
        {
            var candidates = section.Where(p => p.Role != PilotDocumentRole.Unknown && p.Issue == null)
                .Select(Extract).ToArray();
            var facts = candidates.SelectMany(c => c.Facts).ToArray();
            var conflicting = facts.GroupBy(f => f.Field)
                .Where(g => g.Select(f => f.Value).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
                .Select(g => g.Key).ToHashSet();
            var buyer = facts.FirstOrDefault(f => f.Field == BuyerInn);
            var buyerIssue = candidates.Any(c => c.InvalidBuyer) || conflicting.Contains(BuyerInn)
                || conflicting.Contains(BuyerName) || candidates.SelectMany(c => c.Branches).Distinct().Skip(1).Any()
                ? "ambiguous_buyer" : buyer == null ? "missing_buyer" : buyer.Value != tenantInn ? "foreign_buyer" : null;
            if (candidates.Any(c => c.InvalidPrice) || conflicting.Overlaps([InvoiceTotal, ContractPrice, Currency]))
                conflicting.UnionWith([InvoiceTotal, ContractPrice, Currency]);
            var accepted = buyerIssue == null ? facts.Where(f => !conflicting.Contains(f.Field)).ToArray() : [];
            var required = new[] { BuyerInn, Item, Currency, section.First().Role == PilotDocumentRole.Contract ? ContractPrice : InvoiceTotal };
            var issue = buyerIssue ?? (conflicting.Count != 0 ? "conflicting_fields" :
                required.Except(accepted.Select(f => f.Field)).Any() ? "missing_fields" : null);
            result.AddRange(section.Select(p => p with
            {
                Text = buyerIssue is "foreign_buyer" or "ambiguous_buyer" ? "" : p.Text,
                Facts = accepted.Where(f => f.PageNumber == p.PageNumber).ToArray(),
                Issue = p.Issue ?? issue
            }));
        }
        return result;
    }
}
