using AlfaVovremya.Application;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Api;

/// <summary>
/// Начало демо: два агента, доступы во всех состояниях и заявки на разных этапах. Данные проходят через те же сервисы и правила,
/// что и настоящие действия, а не пишутся в таблицы. Черновики агентов не занимают лимиты клиентов, поэтому прежние сценарии
/// (радар кофейни, контроферта логистики) работают как раньше. Действия агента здесь — за него, пока нет входа агента (A4).
/// </summary>
public sealed class DemoData(
    AlfaVovremya.Infrastructure.Pipeline.DemoDraftChecks checks,
    LoanApplicationService loans,
    AgentMandateService mandates,
    AgentDraftService drafts,
    IAgentRepository agents,
    ILoanApplicationRepository applications,
    AlfaVovremya.Application.Offers.OfferService offers,
    AlfaVovremya.Application.Offers.OfferScanner scanner,
    AlfaVovremya.Application.Offers.IOfferRepository offerStore,
    IBorrowerDataGateway gateway)
{
    private const string CoffeeInn = "165552601875";
    private const string LogisticsInn = "6316159084";
    private const string ConstructionInn = "7704301663";
    private const string FactoryInn = "5260913900";

    /// <summary>Заявка завода: ключ прежний — на базе отбора она уже есть, второй не появится.</summary>
    private const string FactoryKey = "demo-seed-factory";

    /// <summary>Залог завода — цех с землёй, оценка 95 млн ₽: под него до 70%, то есть 66,5 млн, запрос 55 млн проходит по LTV.</summary>
    public static readonly Pledge FactoryPledge = new(CollateralType.RealEstate, 95_000_000m);

    private static readonly AgentRef Sokolova = StubAgentDirectory.Sokolova;
    private static readonly AgentRef Demin = StubAgentDirectory.Demin;
    private static readonly ConsentSet AllConsents = new(true, true, true);

    public async Task SeedAsync(CancellationToken ct)
    {
        var anna = Endpoints.Actor("Анна Смирнова");
        var marina = Endpoints.Actor("Марина Ларина");

        // Демо-компании дали согласие на мягкий запрос в бюро при регистрации (J1-R7); новые компании решают сами
        foreach (var company in await gateway.ListDemoCompaniesAsync(ct))
            if (await offerStore.FindPreferenceAsync(company.Inn, ct) is null) await offers.SetPreferenceAsync(company.Inn, true, true, ct);

        // Завод: заявка агента прошла весь путь до аналитика — её видит бэк-офис
        if (await applications.FindByIdempotencyKeyAsync(FactoryInn, FactoryKey, ct) is null
            && await SentOnceAsync(Demin, FactoryInn, marina, new DraftTerms(ProductCode.Secured, 55_000_000, 120, "Модернизация производства", true, false, FactoryPledge), "demo-factory", ct) is { } factory)
            await loans.ConfirmDraftAsync(FactoryInn, factory.Id, AllConsents, factory.DraftRevision, marina, ct);

        // Логистика: одна заявка ждёт подтверждения клиента, вторая — ещё черновик, клиент её не видит
        await SentOnceAsync(Sokolova, LogisticsInn, Endpoints.Actor(null), new DraftTerms(ProductCode.Express, 2_000_000, 24, "Ремонт тягачей", false, false), "demo-logistics", ct);
        await DraftOnceAsync(Sokolova, LogisticsInn, Endpoints.Actor(null), new DraftTerms(ProductCode.Growth, 6_000_000, 36, "Второй склад", false, false), "demo-logistics-draft", ct);

        // Кофейня: клиент вернул заявку агенту с комментарием
        if (await SentOnceAsync(Sokolova, CoffeeInn, anna, new DraftTerms(ProductCode.Express, 800_000, 24, "Кофемашина и витрина", false, false), "demo-coffee", ct) is { } coffee)
            await loans.ReturnDraftAsync(CoffeeInn, coffee.Id, "Срок нужен 36 месяцев, платёж великоват", coffee.DraftRevision, anna, ct);

        // Стройка: запрос доступа без ответа. Кофейня: второму агенту клиент доступ отозвал
        await RequestOnceAsync(Sokolova, ConstructionInn, ct);
        if (await RequestOnceAsync(Demin, CoffeeInn, ct) is { Status: MandateStatus.Pending } denied)
        {
            await mandates.ConfirmAsync(CoffeeInn, denied.Id, anna, ct);
            await mandates.RevokeAsync(CoffeeInn, denied.Id, anna, ct);
        }

        foreach (var company in await gateway.ListDemoCompaniesAsync(ct))
        {
            var history = await offerStore.ListByCompanyAsync(company.Inn, ct);
            if (history.Count != 0) continue;
            var scan = await scanner.ScanAsync(company.Inn, ct);
            var candidate = scan.Created.Where(o => !o.Control && !o.NeedsAnalyst)
                .OrderByDescending(o => o.Priority).ThenBy(o => o.Product).FirstOrDefault();
            if (candidate is not null) await offers.SendAsync(candidate.Id, "Демонстрационный банк", ct);
        }
    }

    private async Task GrantAsync(AgentRef agent, string inn, string client, CancellationToken ct)
    {
        if (await RequestOnceAsync(agent, inn, ct) is { Status: MandateStatus.Pending } requested)
            await mandates.ConfirmAsync(inn, requested.Id, client, ct);
    }

    /// <summary>Запрос доступа, если у пары агент–клиент его ещё не было: перезапуск стенда не возвращает то, что отозвал клиент.</summary>
    private async Task<AgentMandate?> RequestOnceAsync(AgentRef agent, string inn, CancellationToken ct) =>
        (await agents.ListMandatesByAgentAsync(agent.Id, ct)).Any(m => m.CompanyInn == inn)
            ? null
            : await mandates.RequestAsync(agent, inn, MandateRights.All, AgentMandate.DefaultTermDays, ct);

    /// <summary>Черновик, если его ещё не было: перезапуск стенда не воскрешает то, что уже изменили на демо. null — уже был.</summary>
    private async Task<LoanApplication?> DraftOnceAsync(AgentRef agent, string inn, string client, DraftTerms terms, string key, CancellationToken ct)
    {
        if (await applications.FindByIdempotencyKeyAsync(inn, $"{agent.Id}:{key}", ct) is not null) return null;
        await GrantAsync(agent, inn, client, ct);
        return await drafts.CreateAsync(agent, inn, terms, key, ct);
    }

    private async Task<LoanApplication?> SentOnceAsync(AgentRef agent, string inn, string client, DraftTerms terms, string key, CancellationToken ct)
    {
        var draft = await DraftOnceAsync(agent, inn, client, terms, key, ct)
            ?? await applications.FindByIdempotencyKeyAsync(inn, $"{agent.Id}:{key}", ct);
        if (draft?.Status != ApplicationStatus.Draft || draft.History.Any(e => e.To == ApplicationStatus.AwaitingClient)) return null;
        await checks.CompleteAsync(draft, ct);
        return await drafts.SendAsync(agent, inn, draft.Id, ct, acknowledgeWarnings: true);
    }
}
