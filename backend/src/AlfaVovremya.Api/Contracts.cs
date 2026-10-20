using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Recommendations;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Api;

// Контракты API. Доменные объекты наружу не отдаём как есть — только проекции.

public sealed record SubmitApplicationRequest(
    ProductCode Product,
    decimal Amount,
    int TermMonths,
    string Purpose,
    bool Collateral,
    bool Umbrella,
    ConsentsDto Consents,
    ApplicationSource Source = ApplicationSource.Manual);

public sealed record ConsentsDto(bool CreditBureau, bool PersonalData, bool TaxData);

public sealed record RecommendationRequest(string? Text, LoanPurpose? Purpose, decimal? Amount, int? TermMonths, bool? Collateral);

public sealed record SimulationRequest(ProductCode Product, decimal Amount, int TermMonths, bool Collateral, bool Umbrella);

public sealed record UnderwriterDecisionRequest(UnderwriterVerdict Verdict, string? Comment);

public sealed record FaultRequest(string Source, string Mode);

public sealed record ApplicationDto(
    Guid Id,
    string Number,
    string CompanyInn,
    ProductCode Product,
    string ProductName,
    decimal Amount,
    int TermMonths,
    string Purpose,
    bool Collateral,
    bool Umbrella,
    ApplicationSource Source,
    ApplicationStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int EnrichmentAttempts,
    Decision? Decision,
    IReadOnlyList<ApplicationEvent> History,
    IReadOnlyList<DocumentDto> Documents)
{
    public static ApplicationDto From(LoanApplication a) => new(
        a.Id,
        $"A-{a.Number}",
        a.CompanyInn,
        a.Product,
        ProductCatalog.Get(a.Product).Name,
        a.Amount,
        a.TermMonths,
        a.Purpose,
        a.Collateral,
        a.Umbrella,
        a.Source,
        a.Status,
        a.CreatedAt,
        a.UpdatedAt,
        a.EnrichmentAttempts,
        a.Decision,
        a.History.OrderBy(h => h.At).ToList(),
        a.Documents.Select(d => new DocumentDto(d.Id, d.FileName, d.Kind, d.SizeBytes, d.UploadedAt)).ToList());
}

/// <summary>Для бэк-офиса — плюс снимок данных из источников (на каких данных принято решение).</summary>
public sealed record BackofficeApplicationDto(ApplicationDto Application, EnrichmentSnapshot? Snapshot);

public sealed record DocumentDto(Guid Id, string FileName, DocumentKind Kind, long SizeBytes, DateTimeOffset UploadedAt);

public sealed record CompanyProfileDto(CompanyRegistration Registration, int BusinessAgeMonths, bool BankSeesTurnover, decimal AverageMonthlyTurnover)
{
    public static CompanyProfileDto From(CompanyProfile p) => new(p.Registration, p.BusinessAgeMonths, p.BankSeesTurnover, p.AverageMonthlyTurnover);
}

public sealed record CashflowPointDto(DateOnly Date, decimal Balance, bool IsForecast, IReadOnlyList<string> Payments);

public sealed record CashflowDto(decimal AverageMonthlyTurnover, CashGap? Gap, RadarOffer? RadarOffer, IReadOnlyList<CashflowPointDto> Points)
{
    public static CashflowDto From(CashflowInsight insight) => From(insight.Forecast, insight.Offer);

    private static CashflowDto From(CashflowForecast f, RadarOffer? offer) => new(
        Math.Round(f.AverageMonthlyTurnover),
        f.Gap,
        offer,
        f.History.Concat(f.Forecast)
            .Select(p => new CashflowPointDto(p.Date, Math.Round(p.Balance), p.IsForecast, p.Outflows.Select(o => $"{o.Name}: −{o.Amount:N0} ₽").ToList()))
            .ToList());
}

public sealed record AssistantRequest(string Message, IReadOnlyList<AlfaVovremya.Application.Ai.ChatTurn>? History);

public sealed record AiStatusDto(bool LlmAvailable, string? Model, string Mode);
