using AlfaVovremya.Application.Recommendations;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Api;

public sealed record RenewalRequest(int Days);
public sealed record RenewalDecision([property: System.Text.Json.Serialization.JsonRequired] bool Approve);

public sealed record AgentMandateRequest(string Inn, MandateRights[]? Rights, int TermDays = AgentMandate.DefaultTermDays);

public sealed record AgentDraftRequest(ProductCode Product, decimal Amount, int TermMonths, string? Purpose,
    bool Collateral, bool Umbrella, CollateralType? CollateralType = null, decimal? CollateralValue = null,
    IReadOnlyList<PlannedTranche>? Tranches = null, TrancheAdviceRecord? TrancheAdvice = null, Guid? OfferId = null)
{
    public DraftTerms Terms() => new(Product, Amount, TermMonths, Purpose ?? "", Collateral, Umbrella,
        PledgeInput.From(CollateralType, CollateralValue), Tranches, TrancheAdvice, OfferId);
}

public sealed record AgentIdentityDto(string Id, string Name, string Organization);
public sealed record AgentTaskDto(ApplicationDto Application, NextStep Step, long WaitingMinutes);
public sealed record AgentCompanyDto(string Inn, string Ogrn, string Name, string Form, string Region, string Okved);
public sealed record AgentLoanStatusDto(string Status);
public sealed record AgentSimulationDto(Outcome Outcome, Offer? Offer, bool NeedsStatement);
public sealed record AgentProductDto(ProductCode Product, string Name, bool Eligible, Offer? Offer);
public sealed record AgentRecommendationDto(ParsedNeed Need, IReadOnlyList<AgentProductDto> Products);
public sealed record AgentCommissionDto(Guid Id, Guid ApplicationId, decimal Amount, decimal BaseAmount, decimal Rate,
    DateTimeOffset AccruedAt, int TrancheNo = 1);

public sealed record AgentMandateRow(Guid Id, string CompanyInn, string AgentName, string AgentOrganization,
    MandateStatus Status, IReadOnlyList<MandateRights> Rights, int TermDays, DateTimeOffset RequestedAt,
    DateTimeOffset? ConfirmedAt, DateTimeOffset ValidUntil, DateTimeOffset? ClosedAt, string? DecidedBy,
    bool AgentReceivesCommission, MandateRenewal? Renewal = null, string? CompanyName = null, string? CompanyShortName = null)
{
    public static AgentMandateRow From(AgentMandate mandate, DateTimeOffset now, string? companyName = null, string? companyShortName = null)
    {
        var dto = MandateDto.From(mandate, now);
        return new(mandate.Id, mandate.CompanyInn, dto.AgentName, dto.AgentOrganization, dto.Status, dto.Rights,
            dto.TermDays, dto.RequestedAt, dto.ConfirmedAt, dto.ValidUntil, dto.ClosedAt, dto.DecidedBy,
            dto.AgentReceivesCommission, dto.Renewal, companyName, companyShortName);
    }
}
