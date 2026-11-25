using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Feed;
using AlfaVovremya.Application.Lending;
using AlfaVovremya.Application.Notifications;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Offers;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Application.Offers;

/// <summary>Почему по продукту предложения нет — менеджеру и отчёту.</summary>
public sealed record OfferSkip(ProductCode? Product, string Reason);

public sealed record OfferScanResult(string Inn, IReadOnlyList<BankOffer> Created, IReadOnlyList<OfferSkip> Skipped);

/// <summary>
/// Расчёт предложений тем же <see cref="DecisionEngine"/>, что и заявка (J1-R1). Без согласия клиента БКИ не спрашиваем:
/// вместо отчёта — обязательства в банке, и предложение помечено (R7).
/// </summary>
public sealed class OfferScanner(
    IOfferRepository offers,
    ILoanApplicationRepository applications,
    ILoanRepository loans,
    IBorrowerDataGateway gateway,
    DecisionEngine engine,
    CashflowForecaster forecaster,
    RadarControlGroup control,
    TimeProvider clock)
{
    private static readonly decimal[] AmountShares = [1m, 0.75m, 0.5m, 0.25m];

    public async Task<OfferScanResult> ScanAsync(string inn, CancellationToken ct)
    {
        inn = new Inn(inn).Value;
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var skipped = new List<OfferSkip>();
        OfferScanResult Stop(string reason) => new(inn, [], [new(null, reason)]);

        var existing = await offers.ListByCompanyAsync(inn, ct);
        foreach (var stale in existing) stale.ExpireIfDue(now);
        var preference = await offers.FindPreferenceAsync(inn, ct);
        if (preference is { Enabled: false })
        {
            await offers.TrySaveAsync(ct);
            return Stop("Клиент отключил предложения");
        }
        var ownLoans = await loans.ListByCompanyAsync(inn, ct);
        var open = ownLoans.Where(l => l.Status != LoanStatus.Closed).ToList();
        if (open.Any(l => l.DaysPastDue > 0 || l.Status == LoanStatus.Default)) return Stop("Есть просрочка в банке");
        if (open.Any(l => l.HasRedSignal)) return Stop("Открыт красный сигнал по кредиту");
        var history = await applications.ListByCompanyAsync(inn, ct);

        var withBureau = preference is { SoftBureau: true };
        var snapshot = await SnapshotAsync(inn, withBureau, ct);
        if (!snapshot.Account.HasStatements)
        {
            await offers.TrySaveAsync(ct);
            return Stop("Банк не видит обороты: счёт в другом банке, нужна выписка");
        }
        var exposures = OwnExposures.From(history, now, null, ownLoans);
        // Прогноз — с нашими кредитами, как в кабинете: иначе разрыв, который уже закрыт, снова стал бы поводом
        var forecast = forecaster.Build(inn, snapshot.Registration.Industry, snapshot.Account, today, [.. ownLoans.Select(l => LoanCashflow.Of(l, today))]);

        var created = new List<BankOffer>();
        foreach (var product in ProductCatalog.All)
        {
            if (Exclusion(product, existing, history, ownLoans, forecast.Gap, now) is { } reason)
            {
                skipped.Add(new(product.Code, reason));
                continue;
            }
            var pledge = history.Where(a => a.Pledge is not null).MaxBy(a => a.CreatedAt)?.Pledge;
            if (product.Collateral == CollateralPolicy.Required && pledge is null)
            {
                skipped.Add(new(product.Code, "Банк не знает залога клиента"));
                continue;
            }
            var renewal = product.IsRevolving ? open.FirstOrDefault(l => l.IsRevolving) : null;
            var candidate = renewal is null ? Best(product, snapshot, exposures, pledge, forecast.Gap, today)
                : Renewal(product, renewal, snapshot, OwnExposures.From(history, now, renewal.ApplicationId, ownLoans), today);
            if (candidate is not { } best)
            {
                skipped.Add(new(product.Code, Refusal(product, snapshot, exposures, pledge, today)));
                continue;
            }
            var (trigger, reasons, eventOn) = TriggerFor(product, history, ownLoans, snapshot, forecast.Gap, today, exposures, withBureau);
            if (renewal is not null)
            {
                trigger = OfferTrigger.LimitExpiring;
                eventOn = renewal.TermEnd;
                reasons = [$"Лимит действует до {renewal.TermEnd:dd.MM.yyyy}. Можно запросить продление действующего договора"];
            }
            if (!withBureau) reasons.Add("Посчитано по данным банка, без бюро: окончательно — после заявки");
            if (best.NeedsAnalyst) reasons.Add("Условия подтвердит аналитик");
            var offer = new BankOffer(inn, best.Terms, trigger, reasons, OfferPolicy.Priority(trigger, best.NeedsAnalyst, eventOn?.DayNumber - today.DayNumber), best.NeedsAnalyst, withBureau,
                control.IsHoldout(inn), best.Decision.PolicyVersion, best.Decision.ModelVersion, new OfferInternal(best.Decision.Pd, best.Decision.RiskClass, best.Decision.Dscr, snapshot.Registration.Industry.ToString(), renewal?.Id), now, eventOn);
            offers.Add(offer);
            created.Add(offer);
        }
        // Одновременный скан той же компании успел раньше — его предложения и остаются
        if (!await offers.TrySaveAsync(ct)) return new(inn, [], [new(null, "Компанию в это же время пересчитывал другой процесс")]);
        return new(inn, created, skipped);
    }

    private async Task<EnrichmentSnapshot> SnapshotAsync(string inn, bool withBureau, CancellationToken ct)
    {
        if (withBureau) return await gateway.CollectAsync(inn, BureauRequestKind.Soft, ct);
        var known = PartialSnapshot.Empty with { Bureau = new BureauReport([], false, 0, 0) };
        var result = await gateway.CollectMissingAsync(inn, known, BureauRequestKind.Soft, ct);
        return result.Unavailable.Count == 0 ? result.Collected.ToSnapshot(clock.GetUtcNow()) : throw new ExternalSourceUnavailableException(result.Unavailable[0]);
    }

    /// <summary>Исключения R5 по одному; null — предлагать можно.</summary>
    private static string? Exclusion(CreditProduct product, IReadOnlyList<BankOffer> existing, IReadOnlyList<LoanApplication> history, IReadOnlyList<Loan> ownLoans, CashGap? gap, DateTimeOffset now)
    {
        if (existing.Any(o => o.IsOpen && o.Product == product.Code)) return "Открытое предложение уже есть";
        if (history.Any(a => a.Product == product.Code && OwnExposures.IsOpen(a))) return "Открыта заявка на продукт";
        if (product.IsRevolving && ownLoans.Any(l => l.IsRevolving && l.Status != LoanStatus.Closed && l.TermEnd.DayNumber - l.BusinessDate.DayNumber > OfferPolicy.LimitExpiringDays)) return "Лимит уже действует";
        if (product.IsRevolving && ownLoans.FirstOrDefault(l => l.IsRevolving && l.Status != LoanStatus.Closed) is { } active)
        {
            if (active.RestructuringProblem is { } problem) return problem;
            if (active.BusinessDate >= active.TermEnd) return "Срок лимита закончился";
            if (existing.Any(o => o.RenewalLoanId == active.Id && o.EventOn == active.TermEnd && o.RenewalRequestId is not null))
                return "Запрос продления на этот срок уже передан";
        }
        if (product.IsRevolving && gap is { Structural: true }) return "Отток структурный: овердрафт его не лечит";
        if (existing.Any(o => o.Product == product.Code && o.Status == OfferStatus.Dismissed && o.ClosedAt > now.AddDays(-OfferPolicy.DismissedPauseDays))) return $"Клиент закрыл предложение меньше {OfferPolicy.DismissedPauseDays} дней назад";
        return null;
    }

    private sealed record Candidate(OfferTerms Terms, Decision Decision, bool NeedsAnalyst);

    private Candidate? Renewal(CreditProduct product, Loan loan, EnrichmentSnapshot snapshot, IReadOnlyList<BankExposure> exposures, DateOnly today)
    {
        const int months = LendingPolicy.OverdraftExtensionMonths;
        var decision = engine.Decide(snapshot, new LoanRequest(product.Code, loan.ApprovedAmount, months, false, false), today, exposures);
        if (decision.Outcome is not (Outcome.Approved or Outcome.ManualReview) || decision.Offer?.Amount != loan.ApprovedAmount) return null;
        var preview = loan.PreviewRestructuring(0, months);
        return new(new(product.Code, loan.ApprovedAmount, months, loan.Rate, preview.NewPayment, false, null), decision, true);
    }

    /// <summary>Сетка сумм: самая большая, которую движок одобрит сам; нет такой — которую решит аналитик.</summary>
    private Candidate? Best(CreditProduct product, EnrichmentSnapshot snapshot, IReadOnlyList<BankExposure> exposures, Pledge? pledge, CashGap? gap, DateOnly today)
    {
        var term = product.MinTerm == product.MaxTerm ? product.MinTerm : Math.Clamp(product.Code switch { ProductCode.Express => 24, ProductCode.Growth => 36, _ => 84 }, product.MinTerm, product.MaxTerm);
        var collateral = product.Collateral == CollateralPolicy.Required;
        Decision Decide(decimal amount) => engine.Decide(snapshot, new LoanRequest(product.Code, amount, term, collateral, false, collateral ? pledge : null), today, exposures);
        var limit = Decide(product.MaxAmount).Limit;
        // Овердрафт — под разрыв с запасом, а не весь лимит
        if (product.IsRevolving && gap is { Structural: false }) limit = Math.Min(limit, Math.Max(product.MinAmount, gap.SuggestedLimit));
        Candidate? manual = null;
        foreach (var share in AmountShares)
        {
            var amount = CreditPolicy.RoundDown(limit * share);
            if (amount < product.MinAmount) break;
            var decision = Decide(amount);
            if (decision.Outcome is not (Outcome.Approved or Outcome.ManualReview) || decision.Offer is not { } offer || offer.Amount != amount) continue;
            var candidate = new Candidate(new OfferTerms(product.Code, amount, term, offer.Rate, offer.MonthlyPayment, collateral, collateral ? pledge : null), decision, decision.Outcome == Outcome.ManualReview);
            if (!candidate.NeedsAnalyst) return candidate;
            manual ??= candidate;
        }
        return manual;
    }

    private string Refusal(CreditProduct product, EnrichmentSnapshot snapshot, IReadOnlyList<BankExposure> exposures, Pledge? pledge, DateOnly today)
    {
        var collateral = product.Collateral == CollateralPolicy.Required;
        var decision = engine.Decide(snapshot, new LoanRequest(product.Code, product.MinAmount, product.MinTerm, collateral, false, collateral ? pledge : null), today, exposures);
        return decision.StopFactors.Count > 0 ? decision.StopFactors[0] : decision.LimitReason is { } limit ? $"Лимит меньше минимума продукта: {limit.Text}" : "Движок не одобрит и минимальную сумму";
    }

    private (OfferTrigger, List<string>, DateOnly?) TriggerFor(CreditProduct product, IReadOnlyList<LoanApplication> history, IReadOnlyList<Loan> ownLoans, EnrichmentSnapshot snapshot, CashGap? gap, DateOnly today, IReadOnlyList<BankExposure> exposures, bool withBureau)
    {
        if (product.IsRevolving && gap is { Structural: false, DaysAhead: <= OfferPolicy.GapHorizonDays })
            return (OfferTrigger.CashGap, [$"По прогнозу {gap.Date:dd.MM.yyyy} может не хватить {Text(gap.Amount)}"], gap.Date);
        if (withBureau && history.Where(a => a.Product == product.Code).MaxBy(a => a.CreatedAt) is { Status: ApplicationStatus.Rejected, Decision.DecidedBy: DecisionMaker.Auto } rejected
            && engine.Decide(snapshot, rejected.Request, today, exposures) is { Outcome: Outcome.Approved, Offer: { } reconsidered } && reconsidered.Amount == rejected.Amount)
            return (OfferTrigger.RejectionLifted, [$"Банк повторно проверил исходные условия заявки A-{rejected.Number}: причина автоматического отказа устранена"], null);
        if (!product.IsRevolving && ownLoans.Where(l => !l.IsRevolving && l.Status == LoanStatus.Closed).MaxBy(l => l.ClosedOn) is { } closed)
            return (OfferTrigger.LoanClosed, [$"Вы закрыли кредит К-{closed.Number}"], null);
        if (!product.IsRevolving && ownLoans.FirstOrDefault(l => !l.IsRevolving && l.Status != LoanStatus.Closed && l.PrincipalOutstanding <= l.ApprovedAmount / 2) is { } half)
            return (OfferTrigger.LoanHalfRepaid, [$"Кредит К-{half.Number} погашен больше чем наполовину"], null);
        var (last, previous) = (snapshot.Statements.RevenueLastYear, snapshot.Statements.RevenuePrevYear);
        if (previous > 0 && last >= previous * OfferPolicy.RevenueGrowth)
            return (OfferTrigger.RevenueGrowth, [$"Выручка за год выросла на {Math.Round((last / previous - 1) * 100)}%"], null);
        return (OfferTrigger.Regular, ["По вашим оборотам банк готов рассмотреть кредит"], null);
    }

    private static string Text(decimal amount) => $"{amount:N0} ₽";
}

/// <summary>Скан из очереди: Step — ИНН. Не задерживает заявки: у вида свой цикл и своя параллельность.</summary>
public sealed class OfferScanHandler(OfferScanner scanner, ILogger<OfferScanHandler> logger) : IOutboxHandler
{
    public OutboxKind Kind => OutboxKind.OfferScan;

    public async Task<StepResult> HandleAsync(OutboxWork work, CancellationToken ct)
    {
        var inn = work.Step ?? throw new InvalidOperationException("Скан предложений без ИНН");
        try
        {
            var result = await scanner.ScanAsync(inn, ct);
            logger.LogInformation("Скан предложений: создано {Created}, пропущено {Skipped}", result.Created.Count, result.Skipped.Count);
            return StepResult.Finished;
        }
        catch (ExternalSourceUnavailableException)
        {
            return StepResult.RetryLater;
        }
    }

    public Task DeadLetteredAsync(OutboxWork work, bool sourceUnavailable, CancellationToken ct)
    {
        logger.LogError("Скан предложений не удался, повторы исчерпаны");
        return Task.CompletedTask;
    }
}
