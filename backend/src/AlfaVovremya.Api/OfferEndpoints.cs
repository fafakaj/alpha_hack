using System.Security.Claims;
using AlfaVovremya.Application;
using AlfaVovremya.Application.Offers;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Offers;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Api;

/// <summary>Предложение клиенту: без внутренней оценки, приоритета и контрольной группы.</summary>
public record ClientOfferDto(Guid Id, ProductCode Product, string ProductName, decimal Amount, int TermMonths, decimal Rate, decimal MonthlyPayment, bool Collateral, string Why, IReadOnlyList<string> Reasons,
    bool NeedsAnalyst, bool WithBureau, DateTimeOffset ValidUntil, OfferStatus Status, Guid? RenewalLoanId = null)
{
    public static ClientOfferDto From(BankOffer o) => new(o.Id, o.Product, ProductCatalog.Get(o.Product).Name, o.Amount, o.TermMonths, o.Rate, o.MonthlyPayment, o.Collateral, OfferPolicy.Text(o.Trigger), o.Reasons,
        o.NeedsAnalyst, o.WithBureau, o.ValidUntil, o.Status, o.RenewalLoanId);
}

public sealed record OfferPreferenceDto(bool Enabled, bool SoftBureau);

public sealed record AgentBankOfferDto : ClientOfferDto
{
    public AgentBankOfferDto(BankOffer offer) : base(From(offer))
        => (CompanyInn, CollateralType, CollateralValue) = (offer.CompanyInn, offer.CollateralType, offer.CollateralValue);
    public string CompanyInn { get; }
    public CollateralType? CollateralType { get; }
    public decimal? CollateralValue { get; }
}

public sealed record DismissOfferRequest(string? Reason);

/// <summary>Предложение глазами менеджера: повод, аргументы, приоритет и его составляющие. PD, грейда, балла и DSCR нет.</summary>
public sealed record ManagerOfferDto(Guid Id, string CompanyInn, string? CompanyName, string? Industry, ProductCode Product, string ProductName, decimal Amount, int TermMonths, decimal Rate, decimal MonthlyPayment,
    OfferTrigger Trigger, string Why, IReadOnlyList<string> Reasons, decimal Priority, OfferPriority PriorityParts, bool NeedsAnalyst, bool WithBureau, bool Control, OfferStatus Status, DateTimeOffset CreatedAt,
    DateTimeOffset ValidUntil, DateTimeOffset? PostponedUntil, OfferChannel? Channel, string? AgentId, string? SentBy, DateTimeOffset? SentAt, DateTimeOffset? ViewedAt, string? DismissReason, Guid? ApplicationId)
{
    public static ManagerOfferDto From(BankOffer o, (string Name, string Industry)? company = null) => new(o.Id, o.CompanyInn, company?.Name, o.Industry ?? company?.Industry, o.Product, ProductCatalog.Get(o.Product).Name, o.Amount, o.TermMonths, o.Rate,
        o.MonthlyPayment, o.Trigger, OfferPolicy.Text(o.Trigger), o.Reasons, o.Priority, OfferPolicy.Priority(o.Trigger, o.NeedsAnalyst, o.EventOn is { } day ? day.DayNumber - BankDayOf(o.CreatedAt).DayNumber : null),
        o.NeedsAnalyst, o.WithBureau, o.Control, o.Status, o.CreatedAt, o.ValidUntil, o.PostponedUntil, o.Channel, o.AgentId, o.SentBy, o.SentAt, o.ViewedAt, o.DismissReason, o.ApplicationId);

    private static DateOnly BankDayOf(DateTimeOffset at) => AlfaVovremya.Domain.Lending.BankDay.Of(at);
}

public sealed record OfferAgentDto(string AgentId, string Name, string Organization);

/// <summary>Карточка: аргументы, ответы на возражения, история контактов, кому из агентов можно передать и чем кончилась заявка.</summary>
public sealed record OfferCardDto(ManagerOfferDto Offer, IReadOnlyList<string> Arguments, IReadOnlyList<ObjectionDto> Objections, IReadOnlyList<ManagerOfferDto> History, IReadOnlyList<OfferAgentDto> Agents, OfferResult? Result);

public sealed record ObjectionDto(string Objection, string Answer);

public sealed record AssignOfferRequest(string AgentId);

public sealed record PostponeOfferRequest(int Days);

public sealed record ScanRequest(string? Inn);

public sealed record ScanResultDto(string Inn, int Created, IReadOnlyList<OfferSkip> Skipped);

public sealed record CampaignRequest(string? Name, ProductCode? Product, OfferTrigger? Trigger, decimal MinPriority = 0);

public sealed record CampaignDto(Guid Id, string Name, ProductCode? Product, OfferTrigger? Trigger, decimal MinPriority, CampaignStatus Status, string CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset? LaunchedAt, DateTimeOffset? StoppedAt, int Sent)
{
    public static CampaignDto From(OfferCampaign c) => new(c.Id, c.Name, c.Product, c.Trigger, c.MinPriority, c.Status, c.CreatedBy, c.CreatedAt, c.LaunchedAt, c.StoppedAt, c.Sent);
}

/// <summary>Предложения банка (J1): кабинет клиента, рабочее место менеджера, кампании и воронка.</summary>
public static class OfferEndpoints
{
    private const int BadRequest = StatusCodes.Status400BadRequest;
    private const int NotFound = StatusCodes.Status404NotFound;
    private const int Conflict = StatusCodes.Status409Conflict;
    private const int Unprocessable = StatusCodes.Status422UnprocessableEntity;
    private const int Unavailable = StatusCodes.Status503ServiceUnavailable;

    public static void MapOfferApi(this RouteGroupBuilder api)
    {
        var mine = api.MapGroup("/companies/{inn}").WithTags("Предложения").RequiresClient().RequireRateLimiting("client").Problems(Unprocessable, StatusCodes.Status429TooManyRequests);
        mine.MapGet("/offers", async (string inn, OfferService s, CancellationToken ct) => (await s.ListForClientAsync(inn, ct)).Select(ClientOfferDto.From))
            .WithSummary("Предварительно одобренные предложения: сумма, ставка, платёж, почему сейчас");
        mine.MapPost("/offers/{id:guid}/view", async (string inn, Guid id, OfferService s, CancellationToken ct) => ClientOfferDto.From(await s.ViewAsync(inn, id, ct)))
            .Problems(NotFound, Conflict).WithSummary("Клиент открыл предложение (для воронки)");
        mine.MapPost("/offers/{id:guid}/dismiss", async (string inn, Guid id, DismissOfferRequest r, OfferService s, CancellationToken ct) => ClientOfferDto.From(await s.DismissAsync(inn, id, r.Reason, ct)))
            .Problems(BadRequest, NotFound, Conflict).WithSummary("«Неинтересно» с причиной: этот продукт не предлагаем 60 дней");
        mine.MapGet("/offer-preferences", async (string inn, OfferService s, CancellationToken ct) => Preference(await s.PreferenceAsync(inn, ct)))
            .WithSummary("Получать предложения и мягкий запрос в бюро — согласие клиента");
        mine.MapPut("/offer-preferences", async (string inn, OfferPreferenceDto r, OfferService s, CancellationToken ct) => Preference(await s.SetPreferenceAsync(inn, r.Enabled, r.SoftBureau, ct)))
            .Problems(BadRequest, Conflict).WithSummary("Изменить. Отключили — открытые предложения отзываются");

    }

    public static void MapBankOfferApi(this RouteGroupBuilder api)
    {
        var bank = api.MapGroup("/backoffice/offers").WithTags("Предложения").RequiresStaff(BackofficeAuth.OffersPolicy);
        bank.MapGet("", async (OfferService s, IBorrowerDataGateway gateway, CancellationToken ct) =>
            {
                var names = await NamesAsync(gateway, ct);
                return (await s.ListAsync(ct)).Select(o => ManagerOfferDto.From(o, names.TryGetValue(o.CompanyInn, out var n) ? n : null));
            })
            .WithSummary("Возможности: предложения по приоритету. Без PD, балла и снимка");
        bank.MapGet("/metrics", (OfferService s, CancellationToken ct) => s.MetricsAsync(ct))
            .WithSummary("Воронка по каналам, поводам и продуктам; контрольная группа; просрочка выданного по предложениям");
        bank.MapGet("/{id:guid}", async (Guid id, OfferService s, IBorrowerDataGateway gateway, CancellationToken ct) => await CardAsync(await s.GetAsync(id, ct), s, gateway, ct))
            .Problems(NotFound).WithSummary("Карточка: почему сейчас, аргументы, ответы на возражения, история контактов");

        var act = api.MapGroup("/backoffice/offers").WithTags("Предложения").RequiresStaff(BackofficeAuth.OfferActionsPolicy).Problems(NotFound, Conflict, Unprocessable);
        act.MapPost("/scan", async (ScanRequest r, OfferScanner scanner, IBorrowerDataGateway gateway, CancellationToken ct) =>
            {
                var companies = string.IsNullOrWhiteSpace(r.Inn) ? (await gateway.ListDemoCompaniesAsync(ct)).Select(c => c.Inn).ToList() : [r.Inn];
                var results = new List<ScanResultDto>();
                foreach (var inn in companies)
                {
                    var result = await scanner.ScanAsync(inn, ct);
                    results.Add(new(result.Inn, result.Created.Count, result.Skipped));
                }
                return results;
            })
            .Problems(BadRequest, Unavailable).WithSummary("Пересчитать предложения: компания или все демо-компании. Почему нет — в ответе");
        act.MapPost("/{id:guid}/send", async (Guid id, ClaimsPrincipal user, OfferService s, CancellationToken ct) => ManagerOfferDto.From(await s.SendAsync(id, Manager(user), ct)))
            .WithSummary("Показать клиенту. Не больше двух за 30 дней; контрольной группе — нельзя");
        act.MapPost("/{id:guid}/withdraw", async (Guid id, OfferService s, CancellationToken ct) => ManagerOfferDto.From(await s.WithdrawAsync(id, ct)))
            .WithSummary("Отозвать");
        act.MapPost("/{id:guid}/assign", async (Guid id, AssignOfferRequest r, ClaimsPrincipal user, OfferService s, CancellationToken ct) => ManagerOfferDto.From(await s.AssignAsync(id, r.AgentId, Manager(user), ct)))
            .Problems(BadRequest).WithSummary("Передать агенту: только с действующим доступом к клиенту и правом готовить заявки");
        act.MapPost("/{id:guid}/postpone", async (Guid id, PostponeOfferRequest r, OfferService s, CancellationToken ct) => ManagerOfferDto.From(await s.PostponeAsync(id, r.Days, ct)))
            .Problems(BadRequest).WithSummary("Отложить на days дней");

        var campaigns = api.MapGroup("/backoffice/campaigns").WithTags("Предложения").RequiresStaff(BackofficeAuth.OffersPolicy);
        campaigns.MapGet("", async (OfferService s, CancellationToken ct) => (await s.CampaignsAsync(ct)).Select(CampaignDto.From)).WithSummary("Кампании");
        campaigns.MapPost("", async (CampaignRequest r, ClaimsPrincipal user, OfferService s, CancellationToken ct) => CampaignDto.From(await s.CreateCampaignAsync(r.Name, r.Product, r.Trigger, r.MinPriority, Manager(user), ct)))
            .Problems(BadRequest, Conflict, Unprocessable).WithSummary("Черновик кампании: сегмент по продукту, поводу и приоритету");
        campaigns.MapGet("/{id:guid}/preview", (Guid id, OfferService s, CancellationToken ct) => s.PreviewAsync(id, ct)).Problems(NotFound).WithSummary("Сколько клиентов и кого отсеют частота и контрольная группа");
        campaigns.MapPost("/{id:guid}/launch", async (Guid id, ClaimsPrincipal user, OfferService s, CancellationToken ct) => CampaignDto.From(await s.LaunchAsync(id, Manager(user), ct)))
            .RequiresStaff(BackofficeAuth.FeedEditorPolicy).Problems(NotFound, Conflict, Unprocessable).WithSummary("Запустить (роль marketing)");
        campaigns.MapPost("/{id:guid}/stop", async (Guid id, OfferService s, CancellationToken ct) => CampaignDto.From(await s.StopAsync(id, ct)))
            .RequiresStaff(BackofficeAuth.FeedEditorPolicy).Problems(NotFound, Conflict, Unprocessable).WithSummary("Остановить: неоткрытые предложения отзываются (роль marketing)");
    }

    private static OfferPreferenceDto Preference(OfferPreference p) => new(p.Enabled, p.SoftBureau);

    private static string Manager(ClaimsPrincipal user) => $"{user.Identity?.Name}";

    private static async Task<Dictionary<string, (string, string)>> NamesAsync(IBorrowerDataGateway gateway, CancellationToken ct)
    {
        try
        {
            return (await gateway.ListDemoCompaniesAsync(ct)).ToDictionary(c => c.Inn, c => (c.ShortName, c.Industry ?? ""));
        }
        catch (ExternalSourceUnavailableException)
        {
            return []; // имя — украшение, список откроется и без реестра
        }
    }

    private static async Task<OfferCardDto> CardAsync(BankOffer offer, OfferService s, IBorrowerDataGateway gateway, CancellationToken ct)
    {
        (string, string)? company = null;
        try
        {
            if (await gateway.FindRegistrationAsync(offer.CompanyInn, ct) is { } r) company = (r.Name, r.Industry.ToString());
        }
        catch (ExternalSourceUnavailableException)
        {
        }
        var history = (await s.HistoryAsync(offer.CompanyInn, ct)).Where(o => o.Id != offer.Id).Select(o => ManagerOfferDto.From(o)).ToList();
        var agents = offer.RenewalLoanId is null ? (await s.AgentsForAsync(offer.CompanyInn, ct)).Select(m => new OfferAgentDto(m.AgentId, m.AgentName, m.AgentOrganization)).ToList() : [];
        return new(ManagerOfferDto.From(offer, company), SalesScript.Arguments(offer), SalesScript.Objections(offer.Product), history, agents, await s.ResultAsync(offer, ct));
    }
}

/// <summary>Подсказки менеджеру: только факты предложения и условия продукта, без обещания одобрения.</summary>
public static class SalesScript
{
    public static IReadOnlyList<string> Arguments(BankOffer o)
    {
        var list = new List<string>(o.Reasons) { $"Платёж {o.MonthlyPayment:N0} ₽ в месяц, ставка {o.Rate * 100:0.##}% — это расчёт тем же движком, что решает по заявке" };
        list.Add(o.NeedsAnalyst ? "Решение подтвердит аналитик — это предварительные условия, не обещание" : "По этим данным движок одобряет без человека; заявка проверит их ещё раз");
        if (o.Product == ProductCode.Overdraft) list.Add("Проценты — только за дни, когда деньги заняты");
        if (TranchesAllowed(o.Product)) list.Add("Можно получить частями: проценты только с выданного");
        return list;
    }

    private static bool TranchesAllowed(ProductCode product) => AlfaVovremya.Domain.Lending.TranchePlan.Allowed(product);

    public static IReadOnlyList<ObjectionDto> Objections(ProductCode product) =>
    [
        new("Дорого", "Покажите платёж и переплату в калькуляторе; досрочное погашение — без комиссии, экономия видна до подтверждения"),
        new("Сейчас не нужно", "Предложение действует 30 дней; можно отложить. Отказ с причиной — и этот продукт не предлагаем 60 дней"),
        new("Боюсь отказа в кредитной истории", "Расчёт предложения — мягкий запрос только с согласия клиента, в истории он не виден"),
        product == ProductCode.Overdraft
            ? new("Это же кредит под высокий процент", "Процент — за дни использования. Плата за лимит небольшая и показана отдельной строкой")
            : new("А если упадут продажи", "Банк предупредит до даты платежа и рассмотрит новый график: отсрочка основного долга до 6 месяцев"),
    ];
}
