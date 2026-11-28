namespace AlfaVovremya.Application.Collection;

/// <summary>Локальное чтение оригинала. tenantInn приходит из авторизованной сделки.</summary>
public interface IPilotDocumentReader
{
    Task<PilotDocumentReadResult> ReadAsync(string fileName, string contentType, ReadOnlyMemory<byte> content,
        string tenantInn, CancellationToken cancellationToken = default);

    Task<PilotDocumentReadResult> ReadVersionAsync(Guid deal, Guid source, int version, string fileName, string contentType,
        ReadOnlyMemory<byte> content, string tenantInn, CancellationToken ct) =>
        ReadAsync(fileName, contentType, content, tenantInn, ct);
}

public enum PilotDocumentRole { Unknown, Invoice, Contract, Statement }
public enum PilotPageMethod { None, TextLayer, Ocr, BankExport }
public enum PilotReadStatus { Complete, Partial, Rejected }

/// <summary>Start — индекс UTF-16 в Text своей страницы. Excerpt равен подстроке по этому индексу.</summary>
public sealed record PilotDocumentFact(string Field, string Value, int PageNumber, int Start, string Excerpt, PilotRegion? Region = null, BankLocation? Bank = null);
public sealed record BankLocation(int Column, string Section, int Record, string Field);
public sealed record PilotRegion(int X, int Y, int Width, int Height, int RasterWidth, int RasterHeight);

/// <summary>FirstPage идентифицирует начало отдельного документа внутри файла.</summary>
public sealed record PilotDocumentPage(int PageNumber, int FirstPage, PilotDocumentRole Role,
    PilotPageMethod Method, string Text, IReadOnlyList<PilotDocumentFact> Facts, string? Issue);

/// <summary>Complete требует полного покрытия и однозначных фактов для каждого документа.
/// ContentSha256 относится к байтам оригинала и не зависит от имени файла.</summary>
public sealed record PilotDocumentReadResult(PilotReadStatus Status, string ContentSha256,
    IReadOnlyList<PilotDocumentPage> Pages, string? Issue, string? Skill = null, string? NextStep = null)
{
    public bool AllowsLanguageTask => Status == PilotReadStatus.Complete ||
        Status == PilotReadStatus.Partial && Pages.Count > 0 &&
        Pages.All(p => p.Issue is null or "missing_fields" or "unknown_role") &&
        Issue is null or "missing_fields" or "unknown_role";
}

public static class PilotDocumentFields
{
    public const string BuyerKpp = "buyer_kpp";
    public const string SellerInn = "seller_inn";
    public const string BuyerInn = "buyer_inn";
    public const string BuyerName = "buyer_name";
    public const string Item = "asset";
    public const string Quantity = "quantity";
    public const string VatTerms = "vat_terms";
    public const string Currency = "currency";
    // Целое число копеек или других сотых долей валюты, в десятичной записи.
    public const string InvoiceTotal = "invoice_total_minor";
    public const string ContractPrice = "contract_price_minor";
}
