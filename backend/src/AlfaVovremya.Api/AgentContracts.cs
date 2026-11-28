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
    IReadOnlyList<PlannedTranche>? Tranches = null, TrancheAdviceRecord? TrancheAdvice = null, Guid? OfferId = null, int? ExpectedRevision = null)
{
    public DraftTerms Terms() => new(Product, Amount, TermMonths, Purpose ?? "", Collateral, Umbrella,
        PledgeInput.From(CollateralType, CollateralValue), Tranches, TrancheAdvice, OfferId);
}

public sealed record AgentIdentityDto(string Id, string Name, string Organization);
public sealed record AgentTaskDto(ApplicationDto Application, NextStep Step, long WaitingMinutes);
public sealed record AgentCompanyDto(string Inn, string Ogrn, string Name, string Form, string Region, string Okved);
public sealed record AgentLoanStatusDto(string Status);
/// <summary>Исход расчёта для агента: только «да на ваших условиях» или «банк ответит после рассмотрения», без цифр банка.</summary>
public enum AgentSimulationOutcome
{
    /// <summary>Предварительно одобряем ровно запрошенные сумму и срок.</summary>
    Preliminary,
    /// <summary>Контроферта или решение аналитика: условия банк предложит клиенту после рассмотрения заявки.</summary>
    AfterReview,
    /// <summary>На этих условиях банк сейчас не одобрит. Причины видит только клиент.</summary>
    NotOnTheseTerms,
}

/// <summary>
/// Предварительный расчёт для агента (P1, J5). Сумму, срок и ставку отдаём, только если банк согласен ровно на то,
/// что агент сам ввёл, — это его цифры и ставка по ним. Контроферта раскрыла бы предел лимита клиента
/// (агент ввёл бы заведомо большую сумму и увидел, сколько банк готов дать), поэтому вместо неё — подсказка.
/// </summary>
public sealed record AgentSimulationDto(AgentSimulationOutcome Outcome, Offer? Offer, bool NeedsStatement, string Hint)
{
    public static AgentSimulationDto From(Decision decision, decimal amount, int termMonths)
    {
        var offer = AgentOffer.OnRequestedTerms(decision.Outcome, decision.Offer, amount, termMonths);
        var outcome = offer is not null ? AgentSimulationOutcome.Preliminary
            : decision.Outcome == AlfaVovremya.Domain.Scoring.Outcome.Rejected ? AgentSimulationOutcome.NotOnTheseTerms
            : AgentSimulationOutcome.AfterReview;
        var hint = outcome switch
        {
            AgentSimulationOutcome.Preliminary => "Предварительно банк согласен на эти сумму и срок. Окончательное решение — после заявки и проверок.",
            AgentSimulationOutcome.AfterReview => "Банк предложит клиенту условия после рассмотрения заявки. Клиент увидит их в своём кабинете.",
            _ => "На этих условиях банк сейчас не одобрит. Причины клиент видит в своём кабинете: обсудите с ним другую сумму, срок или залог.",
        };
        if (decision.NeedsStatement) hint += " Понадобится выписка из банка клиента.";
        return new(outcome, offer, decision.NeedsStatement, hint);
    }
}

/// <summary>Агенту — только условия по его собственному запросу. Контроферта и «до N ₽» раскрыли бы лимит.</summary>
public static class AgentOffer
{
    public static Offer? OnRequestedTerms(Outcome? outcome, Offer? offer, decimal? amount, int? termMonths) =>
        outcome == Outcome.Approved && offer is not null && amount is { } a && termMonths is { } t
            && offer.Amount == a && offer.TermMonths == t
            ? offer
            : null;
}

public sealed record AgentProductDto(ProductCode Product, string Name, bool Eligible, Offer? Offer);
public sealed record AgentRecommendationDto(ParsedNeed Need, IReadOnlyList<AgentProductDto> Products);
public sealed record AgentCommissionDto(Guid Id, Guid ApplicationId, decimal Amount, decimal BaseAmount, decimal Rate,
    DateTimeOffset AccruedAt, int TrancheNo = 1, DateOnly? PayoutDue = null);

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
