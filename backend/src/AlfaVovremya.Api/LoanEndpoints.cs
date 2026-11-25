using System.Security.Claims;
using AlfaVovremya.Application.Lending;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using Microsoft.AspNetCore.Mvc;

namespace AlfaVovremya.Api;

public sealed record LoanPaymentRequest(decimal Amount);

/// <summary>Days или Months — ровно одно. Behaviour: PAY — клиент платит всё, MISS — не платит, PARTIAL — половину наступившего платежа.</summary>
public sealed record AdvanceLoanRequest(int? Days = null, int? Months = null, PaymentBehaviour Behaviour = PaymentBehaviour.Pay);

/// <summary>Задание принято: обработчик доведёт кредит до даты Until; готово, когда она станет датой кредита (businessDate).</summary>
public sealed record AdvanceAcceptedDto(Guid LoanId, DateOnly Until, PaymentBehaviour Behaviour);

public enum LoanAction
{
    /// <summary>Внести платёж.</summary>
    Pay,

    /// <summary>Имитация времени на демо-стенде — только аналитик.</summary>
    Advance,
}

/// <summary>Кредит в кабинете клиента. Внутренней оценки банка (PD, балл, грейд) здесь нет: у кредита её нет вовсе.</summary>
public sealed record LoanDto(
    Guid Id, string Number, Guid ApplicationId, ProductCode Product, string ProductName, bool Revolving, LoanStatus Status,
    decimal ApprovedAmount, decimal Rate, int TermMonths, DateOnly OpenedOn, DateOnly BusinessDate, DateOnly? ClosedOn,
    decimal PrincipalOutstanding, decimal DueNow, decimal OverdueAmount, decimal PenaltyDue, decimal AdvanceBalance, int DaysPastDue,
    int PaymentsTotal, int PaymentsPaid, LoanNextStep NextStep)
{
    public static LoanDto From(Loan l)
    {
        var schedule = l.CurrentSchedule.ToList();
        return new(l.Id, $"К-{l.Number}", l.ApplicationId, l.Product, ProductCatalog.Get(l.Product).Name, l.IsRevolving, l.Status,
            l.ApprovedAmount, l.Rate, l.TermMonths, l.OpenedOn, l.BusinessDate, l.ClosedOn,
            l.PrincipalOutstanding, l.DueNow, l.OverdueAmount, l.PenaltyDue, l.AdvanceBalance, l.DaysPastDue,
            schedule.Count, schedule.Count(i => i.IsPaid), LoanNextStep.For(l));
    }
}

public enum PaymentState
{
    Planned,
    Due,
    Overdue,
    Paid,
}

public sealed record LoanPaymentDto(int No, DateOnly DueOn, decimal Total, decimal Principal, decimal Interest, decimal Fee, decimal Paid, PaymentState State);

/// <summary>Операция по кредиту; Actor «Имитация платежа клиента» — платёж сделан на демо.</summary>
public sealed record LoanOperationDto(int No, DateOnly BusinessDate, DateTimeOffset At, LoanOperationKind Kind, decimal Amount, decimal Principal, decimal Interest, decimal Fee, decimal Penalty, string Actor);

public sealed record LoanDetailsDto(LoanDto Loan, IReadOnlyList<LoanPaymentDto> Schedule, IReadOnlyList<LoanOperationDto> Operations, IReadOnlyList<LoanAction> AvailableActions, decimal MaxPayment)
{
    public static LoanDetailsDto ForClient(Loan l) => new(
        LoanDto.From(l),
        l.CurrentSchedule.Select(i => new LoanPaymentDto(i.No, i.DueOn, i.Total, i.Principal, i.Interest, i.Fee, i.Paid,
            i.IsPaid ? PaymentState.Paid : i.IsOverdue(l.BusinessDate) ? PaymentState.Overdue : i.IsDue(l.BusinessDate) ? PaymentState.Due : PaymentState.Planned)).ToList(),
        l.Operations.OrderByDescending(o => o.No).Select(o => new LoanOperationDto(o.No, o.BusinessDate, o.At, o.Kind, o.Amount, o.Principal, o.Interest, o.Fee, o.Penalty, o.Actor)).ToList(),
        l.Status == LoanStatus.Closed ? [] : [LoanAction.Pay],
        l.Status == LoanStatus.Closed ? 0 : l.MaxPayment);
}

/// <summary>Карточка кредита в банке. Discrepancies — сверка остатков с операциями: пусто, если сходится.</summary>
public sealed record BankLoanDto(LoanDetailsDto Details, string CompanyInn, string? AgentId, IReadOnlyList<string> Discrepancies)
{
    public static BankLoanDto From(Loan l, bool timeTravel) => new(
        LoanDetailsDto.ForClient(l) with { AvailableActions = timeTravel && l.Status != LoanStatus.Closed ? [LoanAction.Advance] : [] },
        l.CompanyInn, l.AgentId, l.Reconcile());
}

public sealed record PortfolioRowDto(Guid Id, string Number, string CompanyInn, ProductCode Product, string ProductName, LoanStatus Status, DateOnly OpenedOn, DateOnly BusinessDate,
    decimal ApprovedAmount, decimal PrincipalOutstanding, decimal PenaltyDue, int DaysPastDue)
{
    public static PortfolioRowDto From(LoanRow r) => new(r.Id, $"К-{r.Number}", r.CompanyInn, r.Product, ProductCatalog.Get(r.Product).Name, r.Status, r.OpenedOn, r.BusinessDate,
        r.ApprovedAmount, r.PrincipalOutstanding, r.PenaltyDue, r.DaysPastDue);
}

public sealed record PortfolioBucketDto(DelayBucket Delay, string Days, int Count, decimal Principal, decimal? Share);

/// <summary>Портфель: сводка по всем кредитам и список по фильтру. Principal — остаток основного долга, OverdraftLimits — открытые лимиты.</summary>
public sealed record PortfolioDto(int Open, int Closed, decimal Principal, decimal OverdraftLimits, decimal OverduePrincipal, decimal? OverdueShare, int Defaults,
    IReadOnlyList<PortfolioBucketDto> Buckets, IReadOnlyList<PortfolioRowDto> Loans)
{
    public static PortfolioDto From(IReadOnlyList<PortfolioCell> cells, IReadOnlyList<LoanRow> rows)
    {
        var open = cells.Where(c => c.Status != LoanStatus.Closed).ToList();
        var total = open.Sum(c => c.Principal);
        var overdue = open.Where(c => c.Delay != DelayBucket.None).Sum(c => c.Principal);
        decimal? Share(decimal part) => total == 0 ? null : Math.Round(part / total, 4);
        return new(open.Sum(c => c.Count), cells.Where(c => c.Status == LoanStatus.Closed).Sum(c => c.Count), total, open.Sum(c => c.OverdraftLimits), overdue, Share(overdue),
            open.Where(c => c.Status == LoanStatus.Default).Sum(c => c.Count),
            [.. Enum.GetValues<DelayBucket>().Select(b => (b, cells: open.Where(c => c.Delay == b).ToList()))
                .Select(x => new PortfolioBucketDto(x.b, DelayBuckets.Title(x.b), x.cells.Sum(c => c.Count), x.cells.Sum(c => c.Principal), Share(x.cells.Sum(c => c.Principal))))],
            [.. rows.Select(PortfolioRowDto.From)]);
    }
}

/// <summary>Кредит после выдачи (J3): кабинет клиента, портфель банка и имитация времени на демо.</summary>
public static class LoanEndpoints
{
    private const int NotFound = StatusCodes.Status404NotFound;
    private const int Unprocessable = StatusCodes.Status422UnprocessableEntity;
    private const int TooManyRequests = StatusCodes.Status429TooManyRequests;

    public static void MapLoanApi(this RouteGroupBuilder api)
    {
        var mine = api.MapGroup("/companies/{inn}/loans").WithTags("Кредиты").RequiresClient().RequireRateLimiting("client").Problems(Unprocessable, TooManyRequests);
        mine.MapGet("", async (string inn, LoanService s, CancellationToken ct) => (await s.ListByCompanyAsync(inn, ct)).Select(LoanDto.From))
            .WithSummary("Кредиты компании: остаток, ближайший платёж, просрочка");
        mine.MapGet("/{id:guid}", async (string inn, Guid id, LoanService s, CancellationToken ct) => LoanDetailsDto.ForClient(await s.GetOwnedAsync(inn, id, ct)))
            .Problems(NotFound)
            .WithSummary("Кредит: график, операции, доступные действия");
        mine.MapPost("/{id:guid}/payments", async (string inn, Guid id, LoanPaymentRequest r, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
                [FromHeader(Name = "X-Demo-User")] string? user, LoanService s, CancellationToken ct) =>
                LoanDetailsDto.ForClient(await s.PayAsync(inn, id, r.Amount, Endpoints.Actor(user), idempotencyKey, ct)))
            .Problems(StatusCodes.Status400BadRequest, NotFound, StatusCodes.Status409Conflict)
            .WithSummary("Внести платёж со счёта. Idempotency-Key обязателен: повтор с тем же ключом второй раз не спишет. Лишнее — аванс до даты платежа");

        var bank = api.MapGroup("/backoffice/loans").WithTags("Бэк-офис").RequiresAnalyst();
        bank.MapGet("", async (string? status, string? delay, LoanService s, CancellationToken ct) =>
                PortfolioDto.From(await s.PortfolioAsync(ct), await s.ListAsync(Endpoints.ParseEnum<LoanStatus>(status), Endpoints.ParseEnum<DelayBucket>(delay), ct)))
            .WithSummary("Портфель: сводка, корзины просрочки и кредиты по фильтру (status; delay: NONE | UP_TO_30 | UP_TO_60 | BEFORE_DEFAULT | DEFAULT)");
        bank.MapGet("/{id:guid}", async (Guid id, LoanService s, IConfiguration config, CancellationToken ct) => BankLoanDto.From(await s.GetAsync(id, ct), TimeTravel(config)))
            .Problems(NotFound)
            .WithSummary("Карточка кредита: график, операции, сверка остатков");

        // Сдвигает дату одного кредита, а не часы сервера. Флаг независим от Demo:AllowReset
        api.MapPost("/demo/loans/{id:guid}/advance", async (Guid id, AdvanceLoanRequest r, IConfiguration config, LoanService s, ILoggerFactory logs, ClaimsPrincipal user, CancellationToken ct) =>
            {
                if (!TimeTravel(config)) return Results.NotFound();
                var days = await s.AdvanceAsync(id, r.Days, r.Months, r.Behaviour, ct);
                logs.CreateLogger("Demo").LogInformation("{Login} двигает время кредита {LoanId} до {Until} ({Behaviour})", BackofficeAuth.Login(user), id, days.Until, days.Behaviour);
                return Results.Accepted(value: new AdvanceAcceptedDto(id, days.Until, days.Behaviour));
            })
            .RequiresAnalyst()
            .Produces<AdvanceAcceptedDto>(StatusCodes.Status202Accepted)
            .Problems(StatusCodes.Status400BadRequest, NotFound, Unprocessable)
            .WithTags("Демо").WithSummary("Имитация времени по кредиту: {days | months, behaviour: PAY | MISS | PARTIAL}. Флаг Demo:AllowTimeTravel и роль аналитика; флаг выключен — 404");
    }

    private static bool TimeTravel(IConfiguration config) => config.GetValue("Demo:AllowTimeTravel", false);
}
