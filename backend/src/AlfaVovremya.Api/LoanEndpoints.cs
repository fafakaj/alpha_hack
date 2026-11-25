using System.Security.Claims;
using AlfaVovremya.Application;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Lending;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using Microsoft.AspNetCore.Mvc;

namespace AlfaVovremya.Api;

public sealed record LoanPaymentRequest(decimal Amount);

/// <summary>Days или Months — ровно одно. Behaviour: PAY — клиент платит всё, MISS — не платит, PARTIAL — половину наступившего платежа.</summary>
public sealed record AdvanceLoanRequest(int? Days = null, int? Months = null, PaymentBehaviour Behaviour = PaymentBehaviour.Pay);

/// <summary>Задание принято: обработчик доведёт кредит до даты Until; готово, когда она станет датой кредита (businessDate).</summary>
public sealed record AdvanceAcceptedDto(Guid LoanId, DateOnly Until, PaymentBehaviour Behaviour);

/// <summary>Amount — сколько внести; пусто — погасить полностью.</summary>
public sealed record EarlyRepaymentQuoteRequest(decimal? Amount = null, EarlyRepaymentMode Mode = EarlyRepaymentMode.ShorterTerm);

/// <summary>ExpectedTotal — сумма из расчёта, которую видел клиент: если она изменилась, сервер откажет, а не спишет другую.</summary>
public sealed record EarlyRepaymentRequest(decimal ExpectedTotal, decimal? Amount = null, EarlyRepaymentMode Mode = EarlyRepaymentMode.ShorterTerm);

public sealed record RestructuringRequest(int GraceMonths, int ExtendMonths, string? Reason);

public sealed record RestructuringDecisionRequest(bool Approve, string? Comment);

public sealed record ReversalRequest(string? Reason);

public sealed record TrancheDecisionRequest(TrancheVerdict Verdict, string? Comment);

/// <summary>Lines — все невыданные транши договора с новыми датами, суммами, целями и документами.</summary>
public sealed record PlanChangeRequest(IReadOnlyList<PlanChangeLine>? Lines, string? Reason);

/// <summary>Fingerprint — отпечаток плана, который видел клиент.</summary>
public sealed record PlanChangeSignRequest(string? Fingerprint);

public sealed record PlanChangeDecisionRequest(bool Approve, string? Comment);

/// <summary>Изменение плана траншей. Клиенту — без имени аналитика.</summary>
public sealed record PlanChangeDto(Guid Id, string Reason, IReadOnlyList<PlanChangeLine> Lines, string Fingerprint, PlanChangeStatus Status, DateTimeOffset RequestedAt, string? Comment, DateTimeOffset? SignedAt, string? DecidedBy = null);

/// <summary>Spent — сколько денег кредита уже потрачено на цель: на стенде покупки в выписке нет, и остаток выглядел бы полным.</summary>
public sealed record IncomeDropRequest(string Inn, decimal Factor, decimal Spent = 0);

public sealed record IncomeDropDto(string Inn, decimal Factor, int LoansChecked);

/// <summary>Сигнал по кредиту: что будет и что сделать.</summary>
public sealed record SignalDto(SignalCode Code, SignalLevel Level, string Message, string Advice, DateOnly RaisedOn, DateTimeOffset RaisedAt, DateTimeOffset? ResolvedAt);

public sealed record RestructuringDto(Guid Id, string Reason, int GraceMonths, int ExtendMonths, RestructuringStatus Status, DateTimeOffset RequestedAt, string? Comment, DateOnly? AppliedOn, RestructuringPreview? Preview = null,
    string? FirstSignedBy = null, string? DecidedBy = null, double? Dscr = null)
{
    /// <summary>Клиенту — без имён сотрудников и DSCR.</summary>
    public static RestructuringDto ForClient(Loan l, Restructuring r) =>
        new(r.Id, r.Reason, r.GraceMonths, r.ExtendMonths, r.Status, r.RequestedAt, r.Comment, r.AppliedOn, r.IsOpen ? l.PreviewRestructuring(r.GraceMonths, r.ExtendMonths) : null);
}

public sealed record TrancheDocumentDto(Guid Id, int TrancheNo, TrancheDocumentKind Kind, string FileName, long SizeBytes, DateTimeOffset UploadedAt);

public sealed record TrancheDto(int No, decimal Amount, DateOnly PlannedOn, string Purpose, string Document, TrancheStatus Status, DateOnly? DisbursedOn, string? Comment, IReadOnlyList<TrancheDocumentDto> Documents,
    string? FirstSignedBy = null, string? DecidedBy = null)
{
    public static TrancheDto ForClient(Loan l, Tranche t) => new(t.No, t.Amount, t.PlannedOn, t.Purpose, t.Document, t.Status, t.DisbursedOn, t.Comment,
        l.TrancheDocuments.Where(d => d.TrancheNo == t.No).Select(d => new TrancheDocumentDto(d.Id, d.TrancheNo, d.Kind, d.FileName, d.SizeBytes, d.UploadedAt)).ToList());
}

/// <summary>Кредит в кабинете клиента. Внутренней оценки банка (PD, балл, грейд) здесь нет: у кредита её нет вовсе.</summary>
public sealed record LoanDto(
    Guid Id, string Number, Guid ApplicationId, ProductCode Product, string ProductName, bool Revolving, LoanStatus Status,
    decimal ApprovedAmount, decimal Rate, int TermMonths, DateOnly OpenedOn, DateOnly BusinessDate, DateOnly? ClosedOn,
    decimal PrincipalOutstanding, decimal DueNow, decimal OverdueAmount, decimal PenaltyDue, decimal AdvanceBalance, int DaysPastDue,
    int PaymentsTotal, int PaymentsPaid, LoanNextStep NextStep, decimal AvailableLimit, decimal OverdraftDebt, decimal UndrawnAmount, IReadOnlyList<SignalDto> Signals)
{
    public static SignalDto Signal(LoanSignal s) => new(s.Code, s.Level, s.Message, s.Advice, s.RaisedOn, s.RaisedAt, s.ResolvedAt);

    public static LoanDto From(Loan l)
    {
        var schedule = l.CurrentSchedule.ToList();
        return new(l.Id, $"К-{l.Number}", l.ApplicationId, l.Product, ProductCatalog.Get(l.Product).Name, l.IsRevolving, l.Status,
            l.ApprovedAmount, l.Rate, l.TermMonths, l.OpenedOn, l.BusinessDate, l.ClosedOn,
            l.PrincipalOutstanding, l.DueNow, l.OverdueAmount, l.PenaltyDue, l.AdvanceBalance, l.DaysPastDue,
            schedule.Count, schedule.Count(i => i.IsPaid), LoanNextStep.For(l),
            l.AvailableLimit, l.OverdraftDebt, l.UndrawnAmount, l.OpenSignals.Select(Signal).ToList());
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
public sealed record LoanOperationDto(int No, DateOnly BusinessDate, DateTimeOffset At, LoanOperationKind Kind, decimal Amount, decimal Principal, decimal Interest, decimal Fee, decimal Penalty, string Actor, Guid Id, Guid? ReversalOf, string? Note, bool CanReverse = false);

public sealed record LoanDetailsDto(LoanDto Loan, IReadOnlyList<LoanPaymentDto> Schedule, IReadOnlyList<LoanOperationDto> Operations, IReadOnlyList<AvailableAction> AvailableActions, decimal MaxPayment,
    IReadOnlyList<RestructuringDto> Restructurings, IReadOnlyList<TrancheDto> Tranches, int MaxExtendMonths, DateOnly? DrawdownEnd,
    IReadOnlyList<PlanChangeDto> PlanChanges)
{
    public static LoanDetailsDto ForClient(Loan l) => new(
        LoanDto.From(l),
        l.CurrentSchedule.Select(i => new LoanPaymentDto(i.No, i.DueOn, i.Total, i.Principal, i.Interest, i.Fee, i.Paid,
            i.IsPaid ? PaymentState.Paid : i.IsOverdue(l.BusinessDate) ? PaymentState.Overdue : i.IsDue(l.BusinessDate) ? PaymentState.Due : PaymentState.Planned)).ToList(),
        l.Operations.OrderByDescending(o => o.No).Select(o => new LoanOperationDto(o.No, o.BusinessDate, o.At, o.Kind, o.Amount, o.Principal, o.Interest, o.Fee, o.Penalty, o.Actor, o.Id, o.ReversalOf, o.Note)).ToList(),
        ActionCatalog.For(l, ActorRole.Client),
        l.Status == LoanStatus.Closed ? 0 : l.MaxPayment,
        l.Restructurings.OrderByDescending(r => r.RequestedAt).Select(r => RestructuringDto.ForClient(l, r)).ToList(),
        l.Tranches.OrderBy(t => t.No).Select(t => TrancheDto.ForClient(l, t)).ToList(),
        l.Status == LoanStatus.Closed ? 0 : l.MaxExtendMonths,
        l.Tranches.Count > 0 ? l.DrawdownEnd : null,
        l.PlanChanges.OrderByDescending(c => c.RequestedAt).Select(c => new PlanChangeDto(c.Id, c.Reason, c.Lines, c.Fingerprint, c.Status, c.RequestedAt, c.Comment, c.SignedAt)).ToList());
}

/// <summary>
/// Карточка кредита в банке. Discrepancies — сверка остатков с операциями: пусто, если сходится. RestructuringDscr — DSCR при новом графике
/// по свежим данным; TrancheChecks — условия транша, который ждёт решения. Null — источники молчат или решать нечего.
/// </summary>
public sealed record BankLoanDto(LoanDetailsDto Details, string CompanyInn, string? AgentId, IReadOnlyList<string> Discrepancies, IReadOnlyList<SignalDto> SignalHistory,
    double? RestructuringDscr, IReadOnlyList<TrancheCheck>? TrancheChecks)
{
    public static BankLoanDto From(Loan l, bool timeTravel, double? dscr = null, IReadOnlyList<TrancheCheck>? checks = null)
    {
        var reversible = l.Operations.Where(o => l.ReversalProblem(o) is null).Select(o => o.Id).ToHashSet();
        var details = LoanDetailsDto.ForClient(l);
        return new(details with
        {
            AvailableActions = ActionCatalog.For(l, ActorRole.Underwriter, timeTravel),
            Operations = details.Operations.Select(o => o with { CanReverse = reversible.Contains(o.Id) }).ToList(),
            Restructurings = details.Restructurings.Select(r => l.Restructurings.First(x => x.Id == r.Id) is var x ? r with { FirstSignedBy = x.FirstSignedBy, DecidedBy = x.DecidedBy, Dscr = x.Dscr } : r).ToList(),
            PlanChanges = details.PlanChanges.Select(c => c with { DecidedBy = l.PlanChanges.First(x => x.Id == c.Id).DecidedBy }).ToList(),
            Tranches = details.Tranches.Select(t => l.FindTranche(t.No) is var x ? t with { FirstSignedBy = x.FirstSignedBy, DecidedBy = x.DecidedBy } : t).ToList(),
        }, l.CompanyInn, l.AgentId, l.Reconcile(), l.Signals.OrderByDescending(x => x.RaisedAt).Select(LoanDto.Signal).ToList(), dscr, checks);
    }
}

public sealed record PortfolioRowDto(Guid Id, string Number, string CompanyInn, ProductCode Product, string ProductName, LoanStatus Status, DateOnly OpenedOn, DateOnly BusinessDate,
    decimal ApprovedAmount, decimal PrincipalOutstanding, decimal PenaltyDue, int DaysPastDue, string? Discrepancy, IReadOnlyList<SignalCode> Signals)
{
    public static PortfolioRowDto From(LoanRow r) => new(r.Id, $"К-{r.Number}", r.CompanyInn, r.Product, ProductCatalog.Get(r.Product).Name, r.Status, r.OpenedOn, r.BusinessDate,
        r.ApprovedAmount, r.PrincipalOutstanding, r.PenaltyDue, r.DaysPastDue, r.Discrepancy, r.Signals);
}

public sealed record PortfolioBucketDto(DelayBucket Delay, string Days, int Count, decimal Principal, decimal? Share);

/// <summary>Сколько кредитов за последние 30 дней перешли из одной корзины в другую.</summary>
public sealed record BucketMigrationDto(string From, string To, int Count, bool Worse);

/// <summary>Запрос клиента, который ждёт аналитика: новый график или транш.</summary>
public sealed record LoanRequestDto(Guid LoanId, string Number, string CompanyInn, string What, DateTimeOffset At, string Text);

/// <summary>Портфель: сводка по всем кредитам и список по фильтру. Principal — остаток основного долга, OverdraftLimits — открытые лимиты.</summary>
public sealed record PortfolioDto(int Open, int Closed, decimal Principal, decimal OverdraftLimits, decimal OverduePrincipal, decimal? OverdueShare, int Defaults,
    IReadOnlyList<PortfolioBucketDto> Buckets, IReadOnlyList<PortfolioRowDto> Loans, IReadOnlyList<BucketMigrationDto> Migrations, IReadOnlyList<LoanRequestDto> Requests)
{
    public static PortfolioDto From(IReadOnlyList<PortfolioCell> cells, IReadOnlyList<LoanRow> rows, IReadOnlyList<BucketMigration> moves, IReadOnlyList<LoanRequestRow> requests)
    {
        var open = cells.Where(c => c.Status != LoanStatus.Closed).ToList();
        var total = open.Sum(c => c.Principal);
        var overdue = open.Where(c => c.Delay != DelayBucket.None).Sum(c => c.Principal);
        decimal? Share(decimal part) => total == 0 ? null : Math.Round(part / total, 4);
        return new(open.Sum(c => c.Count), cells.Where(c => c.Status == LoanStatus.Closed).Sum(c => c.Count), total, open.Sum(c => c.OverdraftLimits), overdue, Share(overdue),
            open.Where(c => c.Status == LoanStatus.Default).Sum(c => c.Count),
            [.. Enum.GetValues<DelayBucket>().Select(b => (b, cells: open.Where(c => c.Delay == b).ToList()))
                .Select(x => new PortfolioBucketDto(x.b, DelayBuckets.Title(x.b), x.cells.Sum(c => c.Count), x.cells.Sum(c => c.Principal), Share(x.cells.Sum(c => c.Principal))))],
            [.. rows.Select(PortfolioRowDto.From)],
            [.. moves.OrderBy(m => m.From).ThenBy(m => m.To).Select(m => new BucketMigrationDto(DelayBuckets.Title(m.From), DelayBuckets.Title(m.To), m.Count, m.To > m.From))],
            [.. requests.Select(r => new LoanRequestDto(r.LoanId, $"К-{r.Number}", r.CompanyInn, r.What, r.At, r.Text))]);
    }
}

/// <summary>Кредит после выдачи (J3): кабинет клиента, портфель банка и имитация времени на демо.</summary>
public static class LoanEndpoints
{
    private const int BadRequest = StatusCodes.Status400BadRequest;
    private const int Conflict = StatusCodes.Status409Conflict;
    private const int Unavailable = StatusCodes.Status503ServiceUnavailable;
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

        mine.MapPost("/{id:guid}/early-repayment/quote", (string inn, Guid id, EarlyRepaymentQuoteRequest r, LoanService s, CancellationToken ct) => s.QuoteEarlyAsync(inn, id, r.Amount, r.Mode, ct))
            .Problems(BadRequest, NotFound)
            .WithSummary("Расчёт досрочного погашения до подтверждения: сколько спишем, сколько сэкономит, новый график. Ничего не меняет");
        mine.MapPost("/{id:guid}/early-repayment", async (string inn, Guid id, EarlyRepaymentRequest r, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
                [FromHeader(Name = "X-Demo-User")] string? user, LoanService s, CancellationToken ct) =>
                LoanDetailsDto.ForClient(await s.RepayEarlyAsync(inn, id, r.Amount, r.Mode, r.ExpectedTotal, Endpoints.Actor(user), idempotencyKey, ct)))
            .Problems(BadRequest, NotFound, Conflict)
            .WithSummary("Погасить досрочно на показанных условиях. Комиссии нет. Idempotency-Key обязателен");
        mine.MapPost("/{id:guid}/draws", async (string inn, Guid id, LoanPaymentRequest r, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
                [FromHeader(Name = "X-Demo-User")] string? user, LoanService s, CancellationToken ct) =>
                LoanDetailsDto.ForClient(await s.DrawAsync(inn, id, r.Amount, Endpoints.Actor(user), idempotencyKey, ct)))
            .Problems(BadRequest, NotFound, Conflict)
            .WithSummary("Занять из лимита овердрафта. Проценты — за дни и только на занятое");
        mine.MapPost("/{id:guid}/restructurings/preview", (string inn, Guid id, RestructuringRequest r, LoanService s, CancellationToken ct) => s.PreviewRestructuringAsync(inn, id, r.GraceMonths, r.ExtendMonths, ct))
            .Problems(BadRequest, NotFound)
            .WithSummary("Каким станет график: отсрочка основного долга и продление. Ничего не меняет");
        mine.MapPost("/{id:guid}/restructurings", async (string inn, Guid id, RestructuringRequest r, [FromHeader(Name = "X-Demo-User")] string? user, LoanService s, CancellationToken ct) =>
                LoanDetailsDto.ForClient(await s.RequestRestructuringAsync(inn, id, r.GraceMonths, r.ExtendMonths, r.Reason, Endpoints.Actor(user), ct)))
            .Problems(BadRequest, NotFound, Conflict)
            .WithSummary("Попросить новый график; у овердрафта — продление лимита на 12 мес. Решает аналитик");
        mine.MapPost("/{id:guid}/restructurings/{rid:guid}/cancel", async (string inn, Guid id, Guid rid, LoanService s, CancellationToken ct) =>
                LoanDetailsDto.ForClient(await s.CancelRestructuringAsync(inn, id, rid, ct)))
            .Problems(NotFound, Conflict)
            .WithSummary("Отозвать запрос нового графика");
        mine.MapGet("/{id:guid}/export", async (string inn, Guid id, string? kind, LoanService s, CancellationToken ct) => LoanCsv.File(await s.GetOwnedAsync(inn, id, ct), kind))
            .Produces(StatusCodes.Status200OK, typeof(string), "text/csv").Problems(NotFound)
            .WithSummary("График (kind=schedule) или операции (kind=operations) в CSV");
        mine.MapGet("/{id:guid}/tranches/{no:int}/checks", async (string inn, Guid id, int no, LoanService s, CancellationToken ct) => await s.TrancheChecksAsync(await s.GetOwnedAsync(inn, id, ct), no, ct))
            .Problems(NotFound, Unavailable)
            .WithSummary("Условия выдачи транша: что выполнено и что сделать");
        mine.MapPost("/{id:guid}/tranches/{no:int}/request", async (string inn, Guid id, int no, LoanService s, CancellationToken ct) => LoanDetailsDto.ForClient(await s.RequestTrancheAsync(inn, id, no, ct)))
            .Problems(NotFound, Conflict, Unavailable)
            .WithSummary("Запросить выдачу транша: все условия должны быть выполнены");
        mine.MapPost("/{id:guid}/tranches/{no:int}/cancel", async (string inn, Guid id, int no, LoanService s, CancellationToken ct) => LoanDetailsDto.ForClient(await s.CancelTrancheAsync(inn, id, no, ct)))
            .Problems(NotFound, Conflict)
            .WithSummary("Отказаться от невыданного транша: плата за него больше не начисляется");
        mine.MapPost("/{id:guid}/plan-changes", async (string inn, Guid id, PlanChangeRequest r, [FromHeader(Name = "X-Demo-User")] string? user, LoanService s, CancellationToken ct) =>
                LoanDetailsDto.ForClient(await s.RequestPlanChangeAsync(inn, id, r.Lines ?? [], r.Reason, Endpoints.Actor(user), ct)))
            .Problems(BadRequest, NotFound, Conflict)
            .WithSummary("Попросить изменить план невыданных траншей. Решает аналитик, действует после новой подписи клиента");
        mine.MapPost("/{id:guid}/plan-changes/{rid:guid}/cancel", async (string inn, Guid id, Guid rid, LoanService s, CancellationToken ct) =>
                LoanDetailsDto.ForClient(await s.CancelPlanChangeAsync(inn, id, rid, ct)))
            .Problems(NotFound, Conflict)
            .WithSummary("Отозвать изменение плана");
        mine.MapPost("/{id:guid}/plan-changes/{rid:guid}/sign", async (string inn, Guid id, Guid rid, PlanChangeSignRequest r, [FromHeader(Name = "X-Demo-User")] string? user, LoanService s, CancellationToken ct) =>
                LoanDetailsDto.ForClient(await s.SignPlanChangeAsync(inn, id, rid, r.Fingerprint, Endpoints.Actor(user), ct)))
            .Problems(BadRequest, NotFound, Conflict)
            .WithSummary("Подписать новый план траншей. Отпечаток должен совпасть с тем планом, который видел клиент");
        mine.MapPost("/{id:guid}/tranches/{no:int}/documents", async (string inn, Guid id, int no, IFormFile file, [FromForm] string? kind, LoanService s, CancellationToken ct) =>
            {
                if (file.Length > DocumentPolicy.MaxSizeBytes) return Results.Problem("Файл больше 5 МБ", statusCode: 413);
                using var buffer = new MemoryStream();
                await file.CopyToAsync(buffer, ct);
                var documentKind = Endpoints.ParseEnum<TrancheDocumentKind>(kind) ?? TrancheDocumentKind.Basis;
                return Results.Ok(LoanDetailsDto.ForClient(await s.UploadTrancheDocumentAsync(inn, id, no, documentKind, new UploadedFile(file.FileName, file.ContentType, buffer.ToArray()), ct)));
            })
            .DisableAntiforgery().Accepts<IFormFile>("multipart/form-data").Produces<LoanDetailsDto>()
            .Problems(BadRequest, NotFound, Conflict, StatusCodes.Status413PayloadTooLarge)
            .WithSummary("Документ транша: BASIS — основание, USAGE_PROOF — подтверждение трат этого транша");

        var bank = api.MapGroup("/backoffice/loans").WithTags("Бэк-офис").RequiresAnalyst();
        bank.MapGet("", async (string? status, string? delay, string? signal, LoanService s, CancellationToken ct) =>
                PortfolioDto.From(await s.PortfolioAsync(ct), await s.ListAsync(Endpoints.ParseEnum<LoanStatus>(status), Endpoints.ParseEnum<DelayBucket>(delay), Endpoints.ParseEnum<SignalCode>(signal), ct),
                    await s.MigrationsAsync(ct), await s.RequestsAsync(ct)))
            .WithSummary("Портфель: сводка, корзины и миграция между ними, запросы клиентов, кредиты по фильтру (status; delay: NONE | UP_TO30 | UP_TO60 | BEFORE_DEFAULT | DEFAULT; signal)");
        bank.MapGet("/{id:guid}", (Guid id, LoanService s, IConfiguration config, CancellationToken ct) => CardAsync(s.GetAsync(id, ct), s, config, ct))
            .Problems(NotFound)
            .WithSummary("Карточка кредита: график, операции, сигналы, сверка остатков, запросы клиента");
        bank.MapGet("/{id:guid}/export", async (Guid id, string? kind, LoanService s, CancellationToken ct) => LoanCsv.File(await s.GetAsync(id, ct), kind))
            .Produces(StatusCodes.Status200OK, typeof(string), "text/csv").Problems(NotFound)
            .WithSummary("График (kind=schedule) или операции (kind=operations) в CSV");
        bank.MapPost("/{id:guid}/restructurings/{rid:guid}/decision", (Guid id, Guid rid, RestructuringDecisionRequest r, ClaimsPrincipal user, LoanService s, IConfiguration config, CancellationToken ct) =>
                CardAsync(s.DecideRestructuringAsync(id, rid, r.Approve, BackofficeAuth.Actor(user), BackofficeAuth.Login(user), r.Comment, ct), s, config, ct))
            .Problems(BadRequest, NotFound, Conflict, Unprocessable, Unavailable)
            .WithSummary("Решение по новому графику. DSCR считает движок решений; от 50 млн ₽ — две подписи");
        bank.MapPost("/{id:guid}/operations/{oid:guid}/reversal", (Guid id, Guid oid, ReversalRequest r, ClaimsPrincipal user, LoanService s, IConfiguration config, CancellationToken ct) =>
                CardAsync(s.ReverseAsync(id, oid, r.Reason ?? "", BackofficeAuth.Actor(user), BackofficeAuth.Login(user), ct), s, config, ct))
            .Problems(BadRequest, NotFound, Conflict, Unprocessable)
            .WithSummary("Сторно платежа новой операцией со ссылкой на прежнюю; причина обязательна");
        bank.MapPost("/{id:guid}/tranches/{no:int}/decision", (Guid id, int no, TrancheDecisionRequest r, ClaimsPrincipal user, LoanService s, IConfiguration config, CancellationToken ct) =>
                CardAsync(s.DecideTrancheAsync(id, no, r.Verdict, BackofficeAuth.Actor(user), BackofficeAuth.Login(user), r.Comment, ct), s, config, ct))
            .Problems(BadRequest, NotFound, Conflict, Unprocessable, Unavailable)
            .WithSummary("Решение по траншу: APPROVE | REQUEST_INFO | DECLINE. От 50 млн ₽ или при красном сигнале — две подписи");
        bank.MapPost("/{id:guid}/plan-changes/{rid:guid}/decision", (Guid id, Guid rid, PlanChangeDecisionRequest r, ClaimsPrincipal user, LoanService s, IConfiguration config, CancellationToken ct) =>
                CardAsync(s.DecidePlanChangeAsync(id, rid, r.Approve, BackofficeAuth.Actor(user), r.Comment, ct), s, config, ct))
            .Problems(BadRequest, NotFound, Conflict)
            .WithSummary("Решение по изменению плана траншей. Согласие план не меняет — нужна подпись клиента");
        bank.MapGet("/{id:guid}/documents/{documentId:guid}", async (Guid id, Guid documentId, LoanService s, IDocumentStore store, CancellationToken ct) =>
            {
                var document = (await s.GetAsync(id, ct)).TrancheDocuments.FirstOrDefault(d => d.Id == documentId) ?? throw new NotFoundException("Документа нет в кредите");
                var content = await store.OpenAsync(documentId, ct) ?? throw new NotFoundException("Файл документа не сохранён");
                return Results.File(content, document.ContentType, document.FileName);
            })
            .Produces(StatusCodes.Status200OK, typeof(byte[]), "application/octet-stream").Problems(NotFound)
            .WithSummary("Скачать документ транша");

        // «Поступления упали»: меняет mock-external и сразу пересчитывает сигналы кредитов компании
        api.MapPost("/demo/income", async (IncomeDropRequest r, IHttpClientFactory http, IConfiguration config, LoanSignalService signals, CancellationToken ct) =>
            {
                if (!TimeTravel(config)) return Results.NotFound();
                var inn = new AlfaVovremya.Domain.Common.Inn(r.Inn).Value;
                if (r.Factor is < 0 or > 2) return Results.Problem("factor — доля от обычных поступлений: 0…2", statusCode: BadRequest);
                var baseUrl = (config["External:BaseUrl"] ?? "http://localhost:5080/").TrimEnd('/');
                if (r.Spent < 0) return Results.Problem("spent — сколько денег кредита потрачено, не меньше нуля", statusCode: BadRequest);
                using var response = await http.CreateClient().PostAsJsonAsync($"{baseUrl}/admin/incomes", new { inn, factor = r.Factor, spent = r.Spent }, ct);
                if (!response.IsSuccessStatusCode) return Results.Problem("mock-external не принял переключатель", statusCode: Unavailable);
                return Results.Ok(new IncomeDropDto(inn, r.Factor, await signals.RefreshCompanyAsync(inn, ct)));
            })
            .RequiresAnalyst()
            .Produces<IncomeDropDto>().Problems(BadRequest, NotFound, Unprocessable, Unavailable)
            .WithTags("Демо").WithSummary("Поступления компании за 30 дней — доля от обычных (0,6 — упали на 40%; 1 — вернуть) и spent — сколько денег кредита потрачено на цель. Флаг Demo:AllowTimeTravel и роль аналитика");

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

    /// <summary>Карточка банка. Источники недоступны — она всё равно откроется, без DSCR и чек-листа.</summary>
    private static async Task<BankLoanDto> CardAsync(Task<Loan> loading, LoanService s, IConfiguration config, CancellationToken ct)
    {
        var loan = await loading;
        double? dscr = null;
        IReadOnlyList<TrancheCheck>? checks = null;
        try
        {
            if (loan.OpenRestructuring is { } request) dscr = await s.RestructuringDscrAsync(loan, request, ct);
            if (loan.Tranches.FirstOrDefault(t => t.Status == TrancheStatus.Requested) is { } tranche) checks = await s.TrancheChecksAsync(loan, tranche.No, ct);
        }
        catch (Exception ex) when (ex is ExternalSourceUnavailableException or AlfaVovremya.Domain.Common.DomainException)
        {
            // Оценку посчитаем при решении: там недоступность источника — ошибка, а не пропуск
        }
        return BankLoanDto.From(loan, TimeTravel(config), dscr, checks);
    }

    private static bool TimeTravel(IConfiguration config) => config.GetValue("Demo:AllowTimeTravel", false);
}
