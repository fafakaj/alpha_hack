using AlfaVovremya.Application.Collection;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Tests;

public sealed class CollectionRequirementTests
{
    private const string Tenant = "7704301663";
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

    private static CollectionDossier Dossier(decimal amount, string form = "ООО", int year = 2026) => new()
    {
        Id = Guid.NewGuid(), Version = 1, CompanyInn = Tenant, AgentId = "test", CollectionYear = year,
        RegistryStatus = "found", Registry = new(Tenant, "Учебный покупатель", form, "000", "28", "Демо-ЕГРЮЛ", "У-01/2026", Now),
        RequestedAmount = amount, TermMonths = 36
    };

    private static CollectionAttachment Document(PilotDocumentRole role, string buyer = Tenant, string currency = "RUB",
        string price = "420000000", string item = "станок СТ-4", bool partial = false, bool wrongQuote = false)
    {
        var values = new Dictionary<string, string> { [PilotDocumentFields.BuyerInn] = buyer,
            [PilotDocumentFields.SellerInn] = "7710140679", [PilotDocumentFields.Currency] = currency,
            [PilotDocumentFields.Item] = item, [role == PilotDocumentRole.Invoice ? PilotDocumentFields.InvoiceTotal : PilotDocumentFields.ContractPrice] = price };
        var text = string.Join('\n', values.Select(p => p.Key + ": " + p.Value));
        var facts = values.Select(p => new PilotDocumentFact(p.Key, p.Value, 1, text.IndexOf(p.Key, StringComparison.Ordinal),
            wrongQuote ? "строка с другой страницы" : p.Key + ": " + p.Value)).ToList();
        var read = new PilotDocumentReadResult(partial ? PilotReadStatus.Partial : PilotReadStatus.Complete, "hash",
            [new(1, 1, role, PilotPageMethod.TextLayer, text, facts, null)], null);
        return CollectionDocuments.FromReader(read, Tenant, "hash", Guid.NewGuid(), "пример.pdf", 500, Now);
    }

    [Theory]
    [InlineData("ООО", 2026, 5000000, "collecting")]
    [InlineData("ООО", 2026, 5000001, "requirementsReview")]
    [InlineData("ООО", 2025, 4000000, "requirementsReview")]
    [InlineData("ИП", 2026, 4000000, "requirementsReview")]
    public void Only_current_applicable_edition_generates_questions(string form, int year, int amount, string status)
    {
        var d = Dossier(amount, form, year);
        d.Evaluate(Now, true);
        Assert.Equal(status, d.Status);
        Assert.Equal(status == "collecting" ? 1 : 0, d.Inbox.Count);
    }

    [Theory]
    [InlineData("7704301664", "RUB", "420000000", "станок СТ-4", false, false)]
    [InlineData("6316159084", "RUB", "420000000", "станок СТ-4", false, false)]
    [InlineData(Tenant, "USD", "420000000", "станок СТ-4", false, false)]
    [InlineData(Tenant, "RUB", "420000001", "станок СТ-4", false, false)]
    [InlineData(Tenant, "RUB", "420000000", "станок СТ-5", false, false)]
    [InlineData(Tenant, "RUB", "420000000", "станок СТ-4", true, false)]
    [InlineData(Tenant, "RUB", "420000000", "станок СТ-4", false, true)]
    public void Unsuitable_contract_does_not_close_collection(string buyer, string currency, string price, string item, bool partial, bool wrongQuote)
    {
        var d = Dossier(4_000_000);
        d.Files.Add(Document(PilotDocumentRole.Invoice));
        d.Files.Add(Document(PilotDocumentRole.Contract, buyer, currency, price, item, partial, wrongQuote));
        d.ContributionAmount = 200000;
        d.Evaluate(Now, false);
        Assert.Equal("collecting", d.Status);
        Assert.NotEmpty(d.OpenItems);
        Assert.Empty(d.Inbox);
    }

    [Fact]
    public void Different_supplier_or_expired_rule_blocks_handoff()
    {
        var d = Dossier(4_000_000);
        d.ContributionAmount = 200000;
        d.Files.Add(Document(PilotDocumentRole.Invoice));
        var contract = Document(PilotDocumentRole.Contract);
        d.Files.Add(contract);
        d.Evaluate(Now, false);
        Assert.Equal("awaitingConfirmation", d.Status);
        var index = contract.Evidence.FindIndex(e => e.Field == PilotDocumentFields.SellerInn);
        contract.Evidence[index] = contract.Evidence[index] with { Value = "7707083893" };
        d.Evaluate(Now, false);
        Assert.Equal("collecting", d.Status);
        d.Evaluate(Now.AddYears(1), false);
        Assert.Equal("requirementsReview", d.Status);
    }

    [Fact]
    public void Rejected_duration_and_conflicting_buyer_branch_require_clarification()
    {
        var d = Dossier(4_000_000);
        d.ContributionAmount = 200000;
        var invoice = Document(PilotDocumentRole.Invoice);
        var contract = Document(PilotDocumentRole.Contract);
        d.Files.AddRange([invoice, contract]);
        d.Apply(new("Срок поставки станка уточню завтра", null, null, null, null), Guid.NewGuid(), Now);
        Assert.Equal(36, d.TermMonths);
        d.Apply(new("36 месяцев нам больше не подходят. Договор уже приложен", null, null, null, null), Guid.NewGuid(), Now);
        Assert.Null(d.TermMonths);
        d.Apply(new(null, null, 36, null, null), Guid.NewGuid(), Now);
        d.Apply(new("36 месяцев уже не подходят, срок пока не определили", null, null, null, null), Guid.NewGuid(), Now);
        d.Evaluate(Now, true);
        Assert.Null(d.TermMonths);
        Assert.Equal("collecting", d.Status);
        d.Apply(new(null, null, 24, null, null), Guid.NewGuid(), Now);
        invoice.Evidence.Add(new(PilotDocumentFields.BuyerKpp, "771001001", invoice.Document.SourceId, 1, "КПП покупателя 771001001"));
        contract.Evidence.Add(new(PilotDocumentFields.BuyerKpp, "771002001", contract.Document.SourceId, 1, "КПП покупателя 771002001"));
        d.Evaluate(Now, true);
        Assert.Equal("collecting", d.Status);
    }

    [Fact]
    public void Promise_is_distinct_from_receipt_and_delivery_only_records_a_changed_question()
    {
        var d = Dossier(4_000_000);
        d.TermMonths = null;
        d.Files.Add(Document(PilotDocumentRole.Invoice));
        d.Apply(new("Договор пришлю завтра", null, null, null, new DateOnly(2026, 10, 21)), Guid.NewGuid(), Now);
        d.Evaluate(Now, false);
        Assert.Empty(d.Inbox);
        d.Evaluate(Now, true);
        d.Evaluate(Now, true);
        var first = Assert.Single(d.Inbox);
        Assert.Contains("200000", first.Text);
        Assert.DoesNotContain("договор", first.Text);
        d.Deliver("Вы обещали договор поставки", Now.AddDays(2), isReminder: true);
        d.Apply(new("Спасибо", null, null, null, null), Guid.NewGuid(), Now.AddDays(2));
        d.Evaluate(Now.AddDays(2), true);
        Assert.Equal(2, d.Inbox.Count);
        Assert.Single(d.Inbox, q => q.Text == first.Text);
        Assert.Contains(d.OpenItems, p => p.Contains("договор"));
        d.Apply(new(null, null, 36, null, null), Guid.NewGuid(), Now);
        d.Evaluate(Now, true);
        Assert.Equal(3, d.Inbox.Count);
        Assert.DoesNotContain("месяц", d.Inbox[1].Text);
        d.Apply(new(null, null, null, 200000, null), Guid.NewGuid(), Now);
        d.Files.Add(Document(PilotDocumentRole.Contract));
        d.Evaluate(Now, true);
        Assert.Equal("awaitingConfirmation", d.Status);
        Assert.False(d.Shared);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("0.001")]
    [InlineData("1000000000001")]
    public void Invalid_amounts_never_change_snapshot(string input)
    {
        var d = Dossier(4_000_000);
        Assert.Throws<DomainException>(() => d.Apply(new(null, decimal.Parse(input, System.Globalization.CultureInfo.InvariantCulture),
            null, null, null), Guid.NewGuid(), Now));
        Assert.Equal(4_000_000, d.RequestedAmount);
    }
}
