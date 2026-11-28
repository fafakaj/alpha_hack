using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Offers;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.DraftChecks;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Offers;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Application.DraftChecks;

/// <summary>
/// Гейт черновика: класс и строка регистрации. Запрещено: БКИ, PD, балл, стоп-факторы, DSCR и прогноз одобрения — согласий клиента ещё нет,
/// решение принимает банк (J17-R4, проверяет архитектурный тест).
/// </summary>
public interface IDraftGate
{
    DraftGateCode Code { get; }

    Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct);
}

public sealed class ClientActiveGate(IBorrowerDataGateway gateway) : IDraftGate
{
    public DraftGateCode Code => DraftGateCode.ClientActive;

    public async Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct)
    {
        var company = await gateway.FindRegistrationAsync(draft.CompanyInn, ct);
        if (company is null) return GateResult.Block("Компании нет в реестре", "Проверьте ИНН");
        if (company.Status != Domain.Borrowers.RegistryStatus.Active)
            return GateResult.Block("Компания не действует по данным реестра", "Проверьте ИНН");
        if (draft.Channel == ApplicationChannel.Direct) return GateResult.Ok("Компания действует по данным реестра");
        return (await gateway.GetAccountProfileAsync(draft.CompanyInn, ct)).HasStatements
            ? GateResult.Ok("Действующий клиент банка")
            : GateResult.Block("Банк не видит действующего расчётного счёта компании", "Проверьте ИНН");
    }
}

public sealed class MandateValidGate(IAgentRepository agents, TimeProvider clock) : IDraftGate
{
    private const int WarnDays = 3;

    public DraftGateCode Code => DraftGateCode.MandateValid;

    public async Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var mandate = draft.AgentId is { } agent ? await agents.FindOpenMandateAsync(agent, draft.CompanyInn, ct) : null;
        if (mandate is null || mandate.StatusAt(now) != MandateStatus.Active)
            return GateResult.Block("Доступ к клиенту не действует", "Запросите доступ");
        if (!mandate.Allows(MandateRights.PrepareApplications, now))
            return GateResult.Block("Доступ действует. Клиент не разрешил готовить заявки", "Посмотреть права");
        var until = mandate.ValidUntil.ToOffset(TimeSpan.FromHours(3));
        return mandate.ValidUntil < now.AddDays(WarnDays) ? GateResult.Warn($"Доступ заканчивается {until:dd.MM.yyyy}", "Продлите доступ") : GateResult.Ok($"Доступ до {until:dd.MM.yyyy}");
    }
}

public sealed class TermsAllowedGate : IDraftGate
{
    public DraftGateCode Code => DraftGateCode.TermsAllowed;

    public Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct)
    {
        try
        {
            var product = ProductCatalog.Get(draft.Product);
            product.EnsureTermsAllowed(draft.Amount, draft.TermMonths);
            product.EnsureCollateralAllowed(draft.Collateral, draft.Pledge);
            TranchePlan.Validated(draft.Product, draft.Amount, draft.TermMonths, draft.Tranches);
            return Task.FromResult(GateResult.Ok("Условия в границах продукта"));
        }
        catch (DomainException ex)
        {
            return Task.FromResult(GateResult.Block(ex.Message, "Исправьте условия"));
        }
    }
}

public sealed class NoDuplicateGate(ILoanApplicationRepository applications, Lending.ILoanRepository loans) : IDraftGate
{
    public DraftGateCode Code => DraftGateCode.NoDuplicate;

    public async Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct)
    {
        var company = (await applications.ListByCompanyAsync(draft.CompanyInn, ct)).Where(a => a.Id != draft.Id);
        // Номер и состояние чужой заявки агенту не раскрываем
        return Applications.OwnExposures.Duplicate(company, draft.Product, await loans.ListByCompanyAsync(draft.CompanyInn, ct)) is null
            ? GateResult.Ok("Открытой заявки на продукт нет")
            : GateResult.Block("У клиента уже есть открытая заявка или лимит на этот продукт", "Уточните у клиента");
    }
}

public sealed class DocsReadyGate : IDraftGate
{
    public DraftGateCode Code => DraftGateCode.DocsReady;

    public Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct) => Task.FromResult(
        draft.Product is not (ProductCode.Secured or ProductCode.Growth) ? (draft.Documents.Count > 0
            ? GateResult.Ok("Документы приложены") : GateResult.Warn("К черновику пока не приложены документы", "Загрузить документ"))
        : draft.Documents.Any(d => d.Kind == DocumentKind.Other) ? GateResult.Ok("Документы приложены")
        : GateResult.Warn(draft.Product == ProductCode.Secured ? "Нет отчёта об оценке залога" : "Нет документа о цели кредита", "Загрузить"));
}

public sealed class TurnoverKnownGate(IBorrowerDataGateway gateway) : IDraftGate
{
    public DraftGateCode Code => DraftGateCode.TurnoverKnown;

    public async Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct) =>
        (await gateway.GetAccountProfileAsync(draft.CompanyInn, ct)).HasStatements || draft.HasBankStatement
            ? GateResult.Ok("Банк видит обороты")
            : GateResult.Warn("Банк не видит обороты: понадобится выписка за 6 месяцев", "Загрузить выписку");
}

public sealed class DataFreshGate(IBorrowerDataGateway gateway) : IDraftGate
{
    public DraftGateCode Code => DraftGateCode.DataFresh;

    /// <summary>Реестр и счёт отвечают. БКИ не спрашиваем: согласия клиента ещё нет.</summary>
    public async Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct)
    {
        await Task.WhenAll(gateway.FindRegistrationAsync(draft.CompanyInn, ct), gateway.GetAccountProfileAsync(draft.CompanyInn, ct));
        return GateResult.Ok("Источники отвечают");
    }
}

public sealed class OfferMatchGate(IOfferRepository offers, TimeProvider clock) : IDraftGate
{
    public DraftGateCode Code => DraftGateCode.OfferMatch;

    public async Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct)
    {
        if (draft.BankOfferId is not { } id) return GateResult.Ok("Черновик создан без предложения банка");
        var offer = await offers.FindAsync(id, ct);
        if (offer is null || offer.CompanyInn != draft.CompanyInn || (draft.Channel == ApplicationChannel.Agent ? offer.Channel != OfferChannel.Agent || offer.AgentId != draft.AgentId : offer.Channel == OfferChannel.Agent) || offer.Control)
            return GateResult.Warn("Предложение недоступно", "Сверьте условия с клиентом");
        if (offer.ValidUntil <= clock.GetUtcNow() || offer.Status is not (OfferStatus.Sent or OfferStatus.Viewed))
            return GateResult.Warn("Предложение банка уже не действует", "Сверьте условия с клиентом");
        return offer.Product == draft.Product && offer.Amount == draft.Amount && offer.TermMonths == draft.TermMonths
            && offer.Collateral == draft.Collateral && offer.CollateralType == draft.CollateralType && offer.CollateralValue == draft.CollateralValue
            ? GateResult.Ok("Условия совпадают с предложением банка")
            : GateResult.Warn($"Условия черновика отличаются от предложения банка на {offer.Amount:N0} ₽ на {offer.TermMonths} мес.", "Сверьте условия с клиентом");
    }
}
