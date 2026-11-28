using System.Globalization;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Application.Lending;

public interface ILoanRepository
{
    Task<Loan?> FindAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<Loan>> ListByCompanyAsync(string companyInn, CancellationToken ct);

    /// <summary>Строки портфеля: сначала с самой долгой просрочкой. Без графиков и операций — их здесь не показывают.</summary>
    Task<IReadOnlyList<LoanRow>> ListAsync(LoanStatus? status, DelayBucket? delay, SignalCode? signal, int limit, CancellationToken ct);

    /// <summary>Портфель одним запросом: сколько кредитов и какой остаток по статусам и корзинам.</summary>
    Task<IReadOnlyList<PortfolioCell>> PortfolioAsync(CancellationToken ct);

    /// <summary>false — кредит в это же время изменили: ничего не записано, загруженное забыто, читать и пробовать заново.</summary>
    Task<bool> TrySaveAsync(CancellationToken ct);

    /// <summary>Кредиты с открытым запросом на новый график или транш — очередь аналитика.</summary>
    Task<IReadOnlyList<LoanRequestRow>> RequestsAsync(CancellationToken ct);

    /// <summary>Переходы между корзинами просрочки за последние 30 дней каждого кредита.</summary>
    Task<IReadOnlyList<BucketMigration>> MigrationsAsync(CancellationToken ct);

    /// <summary>Все кредиты порциями — для сверки.</summary>
    Task<IReadOnlyList<Guid>> OpenIdsAsync(CancellationToken ct);

    /// <summary>Поставить в очередь обработку дней до даты включительно.</summary>
    Task QueueDaysAsync(Guid loanId, LoanDays days, CancellationToken ct);
}

public sealed record LoanRow(Guid Id, long Number, string CompanyInn, ProductCode Product, LoanStatus Status, DateOnly OpenedOn, DateOnly BusinessDate,
    decimal ApprovedAmount, decimal PrincipalOutstanding, decimal PenaltyDue, int DaysPastDue, string? Discrepancy, IReadOnlyList<SignalCode> Signals);

public sealed record LoanRequestRow(Guid LoanId, long Number, string CompanyInn, string What, DateTimeOffset At, string Text);

public sealed record BucketMigration(DelayBucket From, DelayBucket To, int Count);

public sealed record PortfolioCell(LoanStatus Status, DelayBucket Delay, int Count, decimal Principal, decimal OverdraftLimits);

/// <summary>До какой даты вести кредит и как платит клиент; в очереди — строкой «2026-12-25:PARTIAL».</summary>
public sealed record LoanDays(DateOnly Until, PaymentBehaviour Behaviour, bool Calendar = false)
{
    public override string ToString() => $"{Until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}:{(Calendar ? "CALENDAR" : Behaviour.ToString().ToUpperInvariant())}";

    public static LoanDays? Parse(string? step) =>
        step?.Split(':') is [var date, var name]
        && DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until)
            ? name == "CALENDAR" ? new LoanDays(until, PaymentBehaviour.Miss, Calendar: true)
              : Enum.TryParse<PaymentBehaviour>(name, ignoreCase: true, out var behaviour) ? new LoanDays(until, behaviour) : null
            : null;
}

/// <summary>Кредит после выдачи: чтение, платёж клиента, имитация времени.</summary>
public sealed class LoanService(
    ILoanRepository loans,
    TimeProvider clock,
    LoanSignalService? signals = null,
    ILoanApplicationRepository? applications = null,
    IBorrowerDataGateway? gateway = null,
    DecisionEngine? engine = null,
    DocumentPolicy? documents = null,
    IDocumentStore? store = null,
    Offers.IOfferRepository? offers = null)
{
    private const int MaxAttempts = 5;

    /// <summary>Кредиты компании. Весь долг которых уже внесён вперёд — закрываем сразу (см. <see cref="Loan.CloseIfPaidAhead"/>).</summary>
    public async Task<IReadOnlyList<Loan>> ListByCompanyAsync(string inn, CancellationToken ct)
    {
        var list = await loans.ListByCompanyAsync(new Inn(inn).Value, ct);
        if (!list.Any(l => l.CoveredByAdvance)) return list;
        foreach (var loan in list.Where(l => l.CoveredByAdvance)) await CloseIfPaidAheadAsync(loan.Id, ct);
        return await loans.ListByCompanyAsync(new Inn(inn).Value, ct);
    }

    public Task<IReadOnlyList<LoanRow>> ListAsync(LoanStatus? status, DelayBucket? delay, SignalCode? signal, CancellationToken ct) => loans.ListAsync(status, delay, signal, 200, ct);

    public Task<IReadOnlyList<LoanRequestRow>> RequestsAsync(CancellationToken ct) => loans.RequestsAsync(ct);

    public Task<IReadOnlyList<BucketMigration>> MigrationsAsync(CancellationToken ct) => loans.MigrationsAsync(ct);

    public Task<IReadOnlyList<PortfolioCell>> PortfolioAsync(CancellationToken ct) => loans.PortfolioAsync(ct);

    public async Task<Loan> GetAsync(Guid id, CancellationToken ct) =>
        await loans.FindAsync(id, ct) ?? throw new NotFoundException($"Кредит {id} не найден");

    /// <summary>Чужой кредит неотличим от несуществующего.</summary>
    public async Task<Loan> GetOwnedAsync(string inn, Guid id, CancellationToken ct)
    {
        var loan = await GetAsync(id, ct);
        return loan.CompanyInn == new Inn(inn).Value ? loan : throw new NotFoundException($"Кредит {id} не найден");
    }

    /// <summary>Кредит клиента для экрана: если весь долг уже внесён вперёд — сначала закрываем, чтобы не предлагать платить дальше.</summary>
    public async Task<Loan> GetOwnedClosingPaidAsync(string inn, Guid id, CancellationToken ct)
    {
        var loan = await GetOwnedAsync(inn, id, ct);
        return loan.CoveredByAdvance ? await CloseIfPaidAheadAsync(id, ct) : loan;
    }

    private async Task<Loan> CloseIfPaidAheadAsync(Guid id, CancellationToken ct) =>
        await WithSignalsAsync(await ChangeAsync(() => GetAsync(id, ct), loan => loan.CloseIfPaidAhead(LoanActor.System, clock.GetUtcNow()), ct), ct);

    /// <summary>Ключ обязателен: двойное нажатие не должно списать деньги дважды.</summary>
    public async Task<Loan> PayAsync(string inn, Guid id, decimal amount, string actor, string? idempotencyKey, CancellationToken ct)
    {
        var key = ClientKey(idempotencyKey);
        var paid = await ChangeAsync(() => GetOwnedAsync(inn, id, ct), loan => loan.Pay(amount, Owner(inn, actor), clock.GetUtcNow(), key), ct);
        return await WithSignalsAsync(paid, ct);
    }

    public async Task<AccountIncomeResult> PostAccountIncomeAsync(string inn, Guid id, string reference, decimal amount, DateOnly bookedOn, string actor, string login, CancellationToken ct)
    {
        AccountIncomeResult? result = null;
        await ChangeAsync(() => GetOwnedAsync(inn, id, ct),
            loan => result = loan.PostAccountIncome(reference, amount, bookedOn, new LoanActor(actor, ActorRole.Underwriter, login), clock.GetUtcNow()), ct);
        return result!;
    }

    // Приставка: ключ клиента не совпадёт с ключом дня имитации
    private static string ClientKey(string? idempotencyKey) =>
        string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 80
            ? throw new DomainException("Передайте заголовок Idempotency-Key до 80 символов: по нему повтор не спишет деньги дважды")
            : "client:" + idempotencyKey;

    private static LoanActor Owner(string inn, string actor) => new(actor, ActorRole.Client, new Inn(inn).Value);

    // ---------- Клиент ----------

    public async Task<EarlyRepaymentQuote> QuoteEarlyAsync(string inn, Guid id, decimal? amount, EarlyRepaymentMode mode, CancellationToken ct) =>
        (await GetOwnedAsync(inn, id, ct)).QuoteEarlyRepayment(amount, mode);

    public async Task<Loan> RepayEarlyAsync(string inn, Guid id, decimal? amount, EarlyRepaymentMode mode, decimal expectedTotal, string actor, string? idempotencyKey, CancellationToken ct, DateOnly? expectedBusinessDate = null)
    {
        var key = ClientKey(idempotencyKey);
        return await WithSignalsAsync(await ChangeAsync(() => GetOwnedAsync(inn, id, ct), loan => loan.RepayEarly(amount, mode, expectedTotal, Owner(inn, actor), clock.GetUtcNow(), key, expectedBusinessDate), ct), ct);
    }

    public async Task<Loan> DrawAsync(string inn, Guid id, decimal amount, string actor, string? idempotencyKey, CancellationToken ct)
    {
        var key = ClientKey(idempotencyKey);
        return await WithSignalsAsync(await ChangeAsync(() => GetOwnedAsync(inn, id, ct), loan => loan.Draw(amount, Owner(inn, actor), clock.GetUtcNow(), key), ct), ct);
    }

    public async Task<RestructuringPreview> PreviewRestructuringAsync(string inn, Guid id, int grace, int extend, CancellationToken ct) =>
        (await GetOwnedAsync(inn, id, ct)).PreviewRestructuring(grace, extend);

    public async Task<Loan> RequestRestructuringAsync(string inn, Guid id, int grace, int extend, string? reason, string actor, CancellationToken ct, Guid? offerId = null)
    {
        if (offerId is null)
            return await ChangeAsync(() => GetOwnedAsync(inn, id, ct), loan => loan.RequestRestructuring(grace, extend, reason ?? "", Owner(inn, actor), clock.GetUtcNow()), ct);
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var loan = await GetOwnedAsync(inn, id, ct);
            var offer = offers is null ? null : await offers.FindAsync(offerId.Value, ct);
            if (offer is null || offer.CompanyInn != inn || offer.RenewalLoanId != id) throw new NotFoundException("Предложения продления нет");
            if (offer.RenewalRequestId is not null) return loan;
            if (grace != 0 || extend != LendingPolicy.OverdraftExtensionMonths || offer.EventOn != loan.TermEnd || loan.BusinessDate >= loan.TermEnd)
                throw new DomainException("Проверьте срок продления и дату окончания действующего лимита");
            var now = clock.GetUtcNow();
            var request = loan.RequestRestructuring(grace, extend, reason ?? "", Owner(inn, actor), now);
            offer.MarkRenewalRequested(request.Id, now);
            if (await loans.TrySaveAsync(ct)) return loan;
        }
        throw new StaleVersionException("Договор изменился. Откройте актуальные условия");
    }

    public Task<Loan> CancelRestructuringAsync(string inn, Guid id, Guid requestId, CancellationToken ct) =>
        ChangeAsync(() => GetOwnedAsync(inn, id, ct), loan => loan.CancelRestructuring(requestId), ct);

    // ---------- Аналитик ----------

    /// <summary>Решение по новому графику. DSCR — движком решений по свежим данным; от порога крупных решений — две подписи.</summary>
    public async Task<Loan> DecideRestructuringAsync(Guid id, Guid requestId, bool approve, string analyst, string login, string? comment, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (!approve) return await ChangeAsync(() => GetAsync(id, ct), loan => loan.DeclineRestructuring(requestId, analyst, comment, now), ct);
        var current = await GetAsync(id, ct);
        var request = current.Restructurings.FirstOrDefault(r => r.Id == requestId) ?? throw new NotFoundException("Запроса на новый график нет");
        var dscr = await RestructuringDscrAsync(current, request, ct);
        var changed = await ChangeAsync(() => GetAsync(id, ct),
            loan => loan.ApproveRestructuring(requestId, analyst, login, comment, dscr, loan.PrincipalOutstanding >= LoanApplication.FourEyesThreshold, now), ct);
        return await WithSignalsAsync(changed, ct);
    }

    /// <summary>DSCR при новом платеже: тот же движок, остальные обязательства клиента учтены, сам кредит — по новым условиям.</summary>
    public async Task<double> RestructuringDscrAsync(Loan loan, Restructuring request, CancellationToken ct)
    {
        var preview = loan.PreviewRestructuring(request.GraceMonths, request.ExtendMonths);
        var application = await ApplicationAsync(loan, ct);
        var decision = await DecideAsync(application, application.Request with { Amount = Math.Max(1, preview.Principal), TermMonths = loan.IsRevolving ? request.ExtendMonths : Math.Max(1, preview.PaymentsLeft - request.GraceMonths) }, ct);
        return decision.Dscr;
    }

    public async Task<Loan> ReverseAsync(Guid id, Guid operationId, string reason, string analyst, string login, CancellationToken ct) =>
        await WithSignalsAsync(await ChangeAsync(() => GetAsync(id, ct), loan => loan.Reverse(operationId, reason, new LoanActor(analyst, ActorRole.Underwriter, login), clock.GetUtcNow()), ct), ct);

    // ---------- Транши ----------

    /// <summary>Чек-лист транша: стоп-факторы и лимиты — по свежим данным, у которых самого кредита в обязательствах нет.</summary>
    public async Task<IReadOnlyList<TrancheCheck>> TrancheChecksAsync(Loan loan, int no, CancellationToken ct) => loan.CheckTranche(no, await TrancheFactsAsync(loan, ct));

    public async Task<Loan> RequestTrancheAsync(string inn, Guid id, int no, CancellationToken ct)
    {
        var facts = await TrancheFactsAsync(await GetOwnedAsync(inn, id, ct), ct);
        return await ChangeAsync(() => GetOwnedAsync(inn, id, ct), loan => loan.RequestTranche(no, facts, clock.GetUtcNow()), ct);
    }

    public Task<Loan> ProposePlanAsync(Guid id, IReadOnlyList<PlannedTranche> plan, string analyst, CancellationToken ct) =>
        ChangeAsync(() => GetAsync(id, ct), l => l.ProposePlan(plan, analyst, clock.GetUtcNow()), ct);

    public Task<Loan> SignPlanAsync(string inn, Guid id, Guid proposal, string client, CancellationToken ct) =>
        ChangeAsync(() => GetOwnedAsync(inn, id, ct), l => l.SignPlan(proposal, client, clock.GetUtcNow()), ct);

    public Task<Loan> CancelTrancheAsync(string inn, Guid id, int no, CancellationToken ct) =>
        ChangeAsync(() => GetOwnedAsync(inn, id, ct), loan => loan.CancelTranche(no, clock.GetUtcNow()), ct);

    public async Task<Loan> UploadTrancheDocumentAsync(string inn, Guid id, int no, TrancheDocumentKind kind, UploadedFile file, CancellationToken ct)
    {
        var policy = documents ?? throw new InvalidOperationException("Нет правил документов");
        policy.Validate(file);
        var documentId = Guid.NewGuid();
        var current = await GetOwnedAsync(inn, id, ct);
        current.AttachTrancheDocument(new TrancheDocument(documentId, no, kind, policy.SafeName(file.FileName), file.ContentType, file.Length, clock.GetUtcNow()));
        if (store is not null)
        {
            using var content = file.OpenRead();
            await store.AddAsync(current.ApplicationId, documentId, content, file.ContentType, ct);
        }
        return await loans.TrySaveAsync(ct) ? current : throw new StaleVersionException("Кредит в это же время меняет другая операция. Повторите загрузку");
    }

    public async Task<Loan> DecideTrancheAsync(Guid id, int no, TrancheVerdict verdict, string analyst, string login, string? comment, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var facts = verdict == TrancheVerdict.Approve ? await TrancheFactsAsync(await GetAsync(id, ct), ct) : null;
        var changed = await ChangeAsync(() => GetAsync(id, ct), loan =>
        {
            switch (verdict)
            {
                case TrancheVerdict.Approve:
                    loan.ApproveTranche(no, facts!, analyst, login, comment, loan.FindTranche(no).Amount >= LoanApplication.FourEyesThreshold || loan.HasRedSignal, now);
                    break;
                case TrancheVerdict.RequestInfo:
                    loan.AskTrancheInfo(no, analyst, comment);
                    break;
                default:
                    loan.DeclineTranche(no, analyst, comment, now);
                    break;
            }
        }, ct);
        return await WithSignalsAsync(changed, ct);
    }

    private async Task<TrancheFacts> TrancheFactsAsync(Loan loan, CancellationToken ct)
    {
        var application = await ApplicationAsync(loan, ct);
        // Лимит — на весь утверждённый кредит: после пересчёта он мог стать меньше
        var decision = await DecideAsync(application, application.Request with { Amount = loan.ApprovedAmount, TermMonths = loan.TermMonths }, ct);
        var stop = decision.StopFactors.Where(f => !f.Contains("К-" + loan.Number, StringComparison.Ordinal)).ToList();
        return new TrancheFacts(stop, decision.Limit, application.Pledge is null ? null : CreditPolicy.CollateralCap(application.Request));
    }

    private async Task<LoanApplication> ApplicationAsync(Loan loan, CancellationToken ct) =>
        await (applications ?? throw new InvalidOperationException("Нет хранилища заявок")).FindAsync(loan.ApplicationId, ct) ?? throw new NotFoundException("Заявка кредита не найдена");

    private async Task<Decision> DecideAsync(LoanApplication application, LoanRequest request, CancellationToken ct)
    {
        var borrower = gateway is null ? null : await gateway.CollectAsync(application.CompanyInn, BureauRequestKind.Soft, ct);
        // Счёт в другом банке: поток — из выписки заявки, как при решении
        if (borrower is { Account.HasStatements: false } && application.ParsedStatement is { } statement) borrower = borrower with { Account = statement.ToAccountProfile() };
        borrower ??= application.ScoringBorrower ?? throw new DomainException("Нет данных для пересчёта");
        var exposures = await OwnExposures.LoadAsync(applications!, application.CompanyInn, application.Id, clock.GetUtcNow(), ct, loans);
        return (engine ?? new DecisionEngine()).Decide(borrower, request, DateOnly.FromDateTime(clock.GetLocalNow().DateTime), exposures);
    }

    private async Task<Loan> WithSignalsAsync(Loan loan, CancellationToken ct)
    {
        // Кредит закрыт или погашен наполовину — повод пересчитать предложения банка (J1-R2)
        if (offers is not null && (loan.Status == LoanStatus.Closed || !loan.IsRevolving && loan.PrincipalOutstanding <= loan.ApprovedAmount / 2))
            await offers.QueueScanAsync(loan.CompanyInn, ct);
        return signals is null ? loan : await signals.RefreshAsync(loan.Id, ct) ?? loan;
    }

    /// <summary>Сколько дней и месяцев вперёд; задаётся ровно одно.</summary>
    public async Task<LoanDays> AdvanceAsync(Guid id, int? days, int? months, PaymentBehaviour behaviour, CancellationToken ct)
    {
        if (days is null == months is null) throw new DomainException("Укажите либо days, либо months");
        if (days is < 1 or > LoanSimulation.MaxDays || months is < 1 or > 24) throw new DomainException("Вперёд — от 1 дня до 24 месяцев");
        var loan = await GetAsync(id, ct);
        if (loan.Status == LoanStatus.Closed) throw new DomainException("Кредит закрыт: двигать время незачем");
        var work = new LoanDays(days is { } d ? loan.BusinessDate.AddDays(d) : LoanSimulation.AfterMonths(loan, months!.Value), behaviour);
        await loans.QueueDaysAsync(id, work, ct);
        return work;
    }

    /// <returns>false — кредита уже нет.</returns>
    public async Task<bool> ProcessDaysAsync(Guid id, LoanDays days, CancellationToken ct)
    {
        if (await loans.FindAsync(id, ct) is null) return false;
        await ChangeAsync(() => GetAsync(id, ct), loan =>
        {
            var now = clock.GetUtcNow();
            if (days.Calendar)
            {
                while (loan.BusinessDate < days.Until && loan.Status != LoanStatus.Closed)
                    loan.ProcessDay(loan.BusinessDate.AddDays(1), now);
            }
            else LoanSimulation.Run(loan, days.Until, days.Behaviour, now);
        }, ct);
        if (signals is not null) await signals.RefreshAsync(id, ct);
        return true;
    }

    private async Task<Loan> ChangeAsync(Func<Task<Loan>> load, Action<Loan> change, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var loan = await load();
            change(loan);
            if (await loans.TrySaveAsync(ct)) return loan;
        }
        throw new StaleVersionException("Кредит в это же время меняет другая операция. Повторите запрос");
    }
}

public enum TrancheVerdict
{
    Approve,
    RequestInfo,
    Decline,
}

/// <summary>Обработка дней кредита из очереди. Идемпотентна: прошедший день второй раз не считается.</summary>
public sealed class LoanDayHandler(LoanService loans, ILogger<LoanDayHandler> logger) : IOutboxHandler
{
    public OutboxKind Kind => OutboxKind.LoanDay;

    public async Task<StepResult> HandleAsync(OutboxWork work, CancellationToken ct)
    {
        var days = LoanDays.Parse(work.Step) ?? throw new InvalidOperationException($"Непонятное задание по кредиту: {work.Step}");
        return await loans.ProcessDaysAsync(work.SubjectId, days, ct) ? StepResult.Finished : StepResult.Skipped;
    }

    public Task DeadLetteredAsync(OutboxWork work, bool sourceUnavailable, CancellationToken ct)
    {
        logger.LogError("Кредит {LoanId}: дни {Step} не обработаны, повторы исчерпаны", work.SubjectId, work.Step);
        return Task.CompletedTask;
    }
}
