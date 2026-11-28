using System.Globalization;
using System.Text.Json.Serialization;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Collection;

public sealed record CollectionRegistry(string Inn, string Name, string Form, string Ogrn, string Okved,
    string Source, string Edition, DateTimeOffset At);
public sealed record CollectionEvidence(string Field, string Value, Guid SourceId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? Page, string Quote, int? Start = null, PilotRegion? Region = null, BankLocation? Bank = null);
public sealed record CollectionQuestion(Guid Id, string Text, int Version, DateTimeOffset At);
public sealed record CollectionMessage(Guid Id, string Text, string Actor, DateTimeOffset At);
public sealed record CollectionPage(int Page, string Method, string? Issue);
public sealed record CollectionSection(string Role, int FirstPage, int LastPage);
public sealed record CollectionDocument(Guid SourceId, string Name, string Role, string Status, List<CollectionPage> Pages,
    CollectionSection[]? Sections = null, string? Skill = null, string? NextStep = null);
public sealed record CollectionAttachment(CollectionDocument Document, string Hash, long Size, DateTimeOffset At,
    List<CollectionEvidence> Evidence)
{
    public bool Active { get; set; } = true;

    public CollectionAttachment? ForRole(string role)
    {
        if (Document.Role == role) return this;
        var section = Document.Sections?.SingleOrDefault(s => s.Role == role);
        return section == null ? null : this with {
            Document = Document with { Role = role },
            Evidence = Evidence.Where(e => e.Page >= section.FirstPage && e.Page <= section.LastPage).ToList()
        };
    }
}
public sealed record CollectionInput(string? Text, decimal? RequestedAmount, int? TermMonths,
    decimal? ContributionAmount, DateOnly? PromiseContractOn);

public sealed record CollectionCard(Guid Id, string CompanyInn, Guid MandateId, string AgentId, int Version, string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] decimal? RequestedAmount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] decimal? Price,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] decimal? Difference,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] decimal? ContributionAmount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? TermMonths,
    string RuleVersion, List<string> OpenItems, List<CollectionQuestion> Inbox, List<string> Changes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] CollectionRegistry? Registry, string RegistryStatus,
    DateOnly? PromiseContractOn, int? ConfirmedVersion, List<CollectionMessage> Messages, string? ModelRoute,
    CollectionDocument[] Documents, CollectionEvidence[] Evidence, bool Shared);

public sealed class CollectionDossier
{
    public Guid Id { get; init; }
    public required string CompanyInn { get; init; }
    public Guid MandateId { get; init; }
    public required string AgentId { get; init; }
    public int Version { get; set; }
    public string Status { get; set; } = "collecting";
    public string RuleVersion { get; init; } = "У-01/2026";
    public CollectionRegistry? Registry { get; set; }
    public string RegistryStatus { get; set; } = "unknown";
    public int CollectionYear { get; init; }
    public decimal? RequestedAmount { get; set; }
    public int? TermMonths { get; set; }
    public decimal? ContributionAmount { get; set; }
    public decimal? Price { get; set; }
    public decimal? Difference => Price - RequestedAmount;
    public DateOnly? PromiseContractOn { get; set; }
    public bool ReminderDelivered { get; set; }
    public bool Shared { get; set; }
    public int? ConfirmedVersion { get; set; }
    public string? ReturnQuestion { get; set; }
    public string? ReturnField { get; set; }
    public List<string> OpenItems { get; set; } = [];
    public List<string> Changes { get; set; } = [];
    public List<string>? ChangesAfterReturn { get; set; }
    public List<CollectionQuestion> Inbox { get; init; } = [];
    public List<CollectionEvidence> Statements { get; init; } = [];
    public List<CollectionMessage> Messages { get; init; } = [];
    public List<CollectionAttachment> Files { get; init; } = [];
    public string? LastQuestion { get; set; }
    public string? ModelRoute { get; set; }

    public void Apply(CollectionInput input, Guid sourceId, DateTimeOffset now)
    {
        if (input.Text?.Length > 4000) throw new DomainException("Сообщение длиннее 4000 знаков");
        var explicitFields = input;
        var statement = CollectionStatements.Read(input.Text, now);
        input = input with {
            RequestedAmount = input.RequestedAmount ?? statement.RequestedAmount,
            TermMonths = input.TermMonths ?? statement.TermMonths,
            ContributionAmount = input.ContributionAmount ?? statement.ContributionAmount,
            PromiseContractOn = input.PromiseContractOn ?? statement.PromiseContractOn
        };
        if (input.TermMonths is < 1 or > 600) throw new DomainException("Срок должен быть от 1 до 600 месяцев");
        CheckMoney(input.RequestedAmount, false);
        CheckMoney(input.ContributionAmount, true);
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(input.Text)) lines.Add(input.Text.Trim());
        void Statement(string field, string label, decimal value, bool fromForm)
        {
            var formatted = value.ToString("0.##", CultureInfo.InvariantCulture);
            var quote = $"{label}: {formatted}";
            if (fromForm) lines.Add(quote);
            Statements.RemoveAll(e => e.Field == field);
            Statements.Add(new(field, formatted, sourceId, null, fromForm ? quote : input.Text!.Trim()));
            Changes.Add(quote);
        }
        if (input.RequestedAmount is { } amount)
        {
            Statement("requestedAmount", "Запрошено, ₽", amount, explicitFields.RequestedAmount.HasValue);
            RequestedAmount = amount;
        }
        if (TermMonths.HasValue && input.TermMonths == null && input.Text is { } reply &&
            CollectionStatements.MentionsCreditDuration(reply))
        {
            TermMonths = null;
            Statements.RemoveAll(e => e.Field == "termMonths");
            Changes.Add("Уточните актуальный срок кредита");
        }
        if (input.TermMonths is { } term)
        {
            Statement("termMonths", "Срок, мес.", term, explicitFields.TermMonths.HasValue);
            TermMonths = term;
        }
        if (input.ContributionAmount is { } contribution)
        {
            Statement("contributionAmount", "Заявленные собственные средства, ₽", contribution, explicitFields.ContributionAmount.HasValue);
            ContributionAmount = contribution;
        }
        if (input.PromiseContractOn is { } due)
        {
            if (PromiseContractOn != due) ReminderDelivered = false;
            PromiseContractOn = due;
            lines.Add($"Обещан договор к {due:yyyy-MM-dd}");
            Changes.Add(lines[^1]);
        }
        if (lines.Count == 0) return;
        Messages.Add(new(sourceId, string.Join("\n", lines), CompanyInn, now));
        if (Changes.Count == 0) Changes.Add("Получено сообщение клиента");
    }

    public static void CheckMoney(decimal? amount, bool allowZero)
    {
        if (amount is not { } n) return;
        if (n < 0 || (!allowZero && n == 0) || n > 1_000_000_000_000m || n != decimal.Round(n, 2))
            throw new DomainException("Проверьте сумму в рублях и копейках");
    }

    public bool RuleAppliesAt(DateTimeOffset now) =>
        RuleVersion == "У-01/2026" && CollectionYear == 2026 && now.ToOffset(TimeSpan.FromHours(3)).Year == CollectionYear &&
        RegistryStatus == "found" && Registry is { Form: "ООО", Source: "Демо-ЕГРЮЛ", Edition: "У-01/2026" } r &&
        r.Inn == CompanyInn && Inn.IsValid(CompanyInn) && r.At <= now &&
        r.At.ToOffset(TimeSpan.FromHours(3)).Year == CollectionYear && RequestedAmount is not > 5_000_000m;

    public void Evaluate(DateTimeOffset now, bool deliver)
    {
        OpenItems = [];
        var active = Files.Where(f => f.Active).ToList();
        var invoice = active.Select(f => f.ForRole("invoice")).SingleOrDefault(f => f != null);
        var contract = active.Select(f => f.ForRole("contract")).SingleOrDefault(f => f != null);
        Price = DocumentPrice(invoice, PilotDocumentFields.InvoiceTotal);
        Shared = false;
        ConfirmedVersion = null;
        if (!RuleAppliesAt(now))
        {
            Status = "requirementsReview";
            OpenItems.Add("Требования на проверке");
            return;
        }
        if (RequestedAmount is null) OpenItems.Add("Укажите сумму кредита");
        if (invoice?.Document.Status != "complete") OpenItems.Add("У-01.1 — нужен читаемый счёт на покупку станка");
        if (contract?.Document.Status != "complete") OpenItems.Add("У-01.2 — нужен читаемый договор поставки");
        if (active.Any(f => f.Document.Role == "unknown")) OpenItems.Add("Уточните назначение или замените нечитаемый файл");
        if (invoice?.Document.Status == "complete" && contract?.Document.Status == "complete" &&
            (Value(invoice, PilotDocumentFields.SellerInn) is not { } seller || !Inn.IsValid(seller) || seller == CompanyInn ||
             Value(invoice, PilotDocumentFields.BuyerKpp) != Value(contract, PilotDocumentFields.BuyerKpp) ||
             seller != Value(contract, PilotDocumentFields.SellerInn) || DocumentPrice(contract, PilotDocumentFields.ContractPrice) != Price ||
             Value(invoice, PilotDocumentFields.Quantity) != Value(contract, PilotDocumentFields.Quantity) ||
             Value(invoice, PilotDocumentFields.VatTerms) != Value(contract, PilotDocumentFields.VatTerms) ||
             Value(invoice, PilotDocumentFields.BuyerName) is { } invoiceBuyer &&
             Value(contract, PilotDocumentFields.BuyerName) is { } contractBuyer &&
             !string.Equals(invoiceBuyer, contractBuyer, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(Value(invoice, PilotDocumentFields.Item), Value(contract, PilotDocumentFields.Item), StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(Value(invoice, PilotDocumentFields.BuyerInn), Value(contract, PilotDocumentFields.BuyerInn), StringComparison.Ordinal)))
            OpenItems.Add("В счёте и договоре расходятся реквизиты, предмет или цена");
        if (Difference < 0) OpenItems.Add("Запрошенная сумма выше цены станка. Уточните условия");
        if (TermMonths is null) OpenItems.Add("На сколько месяцев нужен кредит?");
        if (Difference > 0 && Difference != ContributionAmount)
            OpenItems.Add($"Из каких средств вы внесёте доплату {Difference.Value.ToString("0.##", CultureInfo.InvariantCulture)} ₽?");
        if (Difference == 0 && ContributionAmount > 0) OpenItems.Add("Уточните размер собственных средств");
        if (ReturnQuestion is { } question) OpenItems.Add(question);
        Status = OpenItems.Count == 0 ? "awaitingConfirmation" : "collecting";

        var ask = OpenItems.Where(s => !s.StartsWith("У-01.2", StringComparison.Ordinal) || PromiseContractOn is null).ToArray();
        var text = string.Join(" ", ask);
        if (deliver && text.Length > 0 && text != LastQuestion) Deliver(text, now);
        if (text.Length == 0) LastQuestion = null;
    }

    public void Deliver(string text, DateTimeOffset now, bool isReminder = false)
    {
        Inbox.Add(new(Guid.NewGuid(), text, Version, now));
        if (!isReminder) LastQuestion = text;
    }

    private static string? Value(CollectionAttachment? file, string field) =>
        file?.Evidence.FirstOrDefault(e => e.Field == field)?.Value;
    private static decimal? DocumentPrice(CollectionAttachment? file, string field) =>
        file?.Document.Status == "complete" && long.TryParse(Value(file, field), NumberStyles.None,
            CultureInfo.InvariantCulture, out var minor) ? minor / 100m : null;

    public CollectionCard Card() => new(
        Id, CompanyInn, MandateId, AgentId, Version, Status == "acceptedWithdrawn" ? "accepted" : Status, RequestedAmount, Price, Difference,
        ContributionAmount, TermMonths, RuleVersion, OpenItems, Inbox, Changes, Registry, RegistryStatus,
        PromiseContractOn, ConfirmedVersion, Messages, ModelRoute,
        Files.Where(f => f.Active).Select(f => f.Document).ToArray(),
        Statements.Concat(Files.Where(f => f.Active).SelectMany(f => f.Evidence)).ToArray(), Shared);
}
