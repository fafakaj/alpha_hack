using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Lending;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Application.Agents;

public static class DraftGates
{
    public static IReadOnlyDictionary<string, Type> Types { get; } = new Dictionary<string, Type>
    {
        ["CLIENT_ACTIVE"] = typeof(ClientActiveGate),
        ["MANDATE_VALID"] = typeof(MandateValidGate),
        ["TERMS_ALLOWED"] = typeof(TermsAllowedGate),
        ["NO_DUPLICATE"] = typeof(NoDuplicateGate),
        ["DOCS_READY"] = typeof(DocumentsReadyGate),
        ["TURNOVER_KNOWN"] = typeof(TurnoverKnownGate),
        ["DATA_FRESH"] = typeof(DataFreshGate),
        ["OFFER_MATCH"] = typeof(OfferMatchGate),
    };
}

public interface IDraftGate
{
    Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct);
}

public abstract class DraftGate : IDraftGate
{
    public abstract Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct);
    protected static GateResult Pass(string text) => new(CheckStatus.Passed, text);
    protected static GateResult Warn(string text, string action) => new(CheckStatus.Warning, text, action);
    protected static GateResult Block(string text, string action) => new(CheckStatus.Blocked, text, action);
}

public sealed class ClientActiveGate(IBorrowerDataGateway data) : DraftGate
{
    public override async Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct)
    {
        var registration = await data.FindRegistrationAsync(draft.CompanyInn, ct);
        if (registration?.Status != RegistryStatus.Active)
            return Block("Компания не действует по данным реестра", "Проверить ИНН");
        return (await data.GetAccountProfileAsync(draft.CompanyInn, ct)).HasStatements
            ? Pass("Действующий клиент банка")
            : Block("У компании нет действующего расчётного счёта в банке", "Проверить ИНН");
    }
}

public sealed class MandateValidGate(IAgentRepository agents, TimeProvider clock) : DraftGate
{
    public override async Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct)
    {
        var mandate = await agents.FindOpenMandateAsync(draft.AgentId!, draft.CompanyInn, ct);
        var now = clock.GetUtcNow();
        if (mandate is null || !mandate.Allows(MandateRights.PrepareApplications, now))
            return Block("Нет действующего доступа на подготовку заявки", "Запросить доступ");
        return mandate.ValidUntil < now.AddDays(3)
            ? Warn("Доступ истекает в ближайшие три дня", "Продлить доступ")
            : Pass("Доступ действует");
    }
}

public sealed class TermsAllowedGate : DraftGate
{
    public override Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct)
    {
        try
        {
            var product = ProductCatalog.Get(draft.Product);
            product.EnsureTermsAllowed(draft.Amount, draft.TermMonths);
            product.EnsureCollateralAllowed(draft.Collateral, draft.Pledge);
            return Task.FromResult(Pass("Условия соответствуют продукту"));
        }
        catch (DomainException ex)
        {
            return Task.FromResult(Block(ex.Message, "Изменить условия"));
        }
    }
}

public sealed class NoDuplicateGate(ILoanApplicationRepository applications, ILoanRepository loans) : DraftGate
{
    public override async Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct)
    {
        var company = await applications.ListByCompanyAsync(draft.CompanyInn, ct);
        var duplicate = OwnExposures.Duplicate(company.Where(a => a.Id != draft.Id), draft.Product, await loans.ListByCompanyAsync(draft.CompanyInn, ct));
        return duplicate is null
            ? Pass("Открытой заявки на продукт нет")
            : Block("У клиента уже есть открытая заявка на этот продукт", "Выбрать другой продукт");
    }
}

public sealed class DocumentsReadyGate : DraftGate
{
    public override Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct)
    {
        if (draft.Collateral && draft.Documents.All(d => d.Kind == DocumentKind.BankStatement))
            return Task.FromResult(Warn("Для залога понадобится подтверждающий документ", "Загрузить документ"));
        return Task.FromResult(draft.Documents.Count > 0
            ? Pass("Документы приложены для рассмотрения банком")
            : Warn("К черновику пока не приложены документы", "Загрузить документ"));
    }
}

public sealed class TurnoverKnownGate(IBorrowerDataGateway data) : DraftGate
{
    public override async Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct)
    {
        var account = await data.GetAccountProfileAsync(draft.CompanyInn, ct);
        return account.AvgDailyIncome > 0 || draft.HasBankStatement
            ? Pass("Данные об оборотах получены")
            : Warn("Потребуется выписка по счёту", "Загрузить выписку");
    }
}

public sealed class DataFreshGate(IBorrowerDataGateway data) : DraftGate
{
    public override async Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct)
    {
        var registration = await data.FindRegistrationAsync(draft.CompanyInn, ct);
        await data.GetAccountProfileAsync(draft.CompanyInn, ct);
        return registration is null
            ? Warn("ЕГРЮЛ не вернул запись о компании", "Проверить ИНН")
            : Pass("ЕГРЮЛ и банк ответили при проверке");
    }
}

public sealed class OfferMatchGate : DraftGate
{
    public override Task<GateResult> CheckAsync(LoanApplication draft, CancellationToken ct) =>
        Task.FromResult(Warn("Черновик подготовлен без привязанного предложения банка", "Проверить условия"));
}
