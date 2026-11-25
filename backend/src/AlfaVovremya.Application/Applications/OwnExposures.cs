using AlfaVovremya.Application.Lending;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Application.Applications;

/// <summary>
/// Собственные обязательства клиента в нашем банке: одобренные и выданные продукты, а также заявки в работе.
/// В бюро их ещё нет, поэтому без этого учёта лимиты складывались бы, а DSCR по новой заявке был бы завышен.
/// Заявки в работе на другие продукты учитываются консервативно: две параллельные заявки не должны вместе превысить
/// DSCR и совокупный лимит, даже если решения по ним принимаются почти одновременно.
/// </summary>
public static class OwnExposures
{
    /// <summary>Банк уже взял на себя обязательство: оферта одобрена, принята, подписывается или кредит выдан.</summary>
    public static readonly IReadOnlySet<ApplicationStatus> Committed = new HashSet<ApplicationStatus>
    {
        ApplicationStatus.Approved,
        ApplicationStatus.OfferAccepted,
        ApplicationStatus.Signing,
        ApplicationStatus.Disbursed,
    };

    /// <summary>
    /// Заявка в банке и ещё не завершена: повторная заявка на тот же продукт была бы дублем.
    /// Черновик агента — не заявка: он не занимает ни продукт, ни лимит клиента.
    /// </summary>
    public static bool IsOpen(LoanApplication a) =>
        !StatusTransitions.NotSent.Contains(a.Status)
        && a.Status is not (ApplicationStatus.Rejected or ApplicationStatus.Cancelled or ApplicationStatus.Disbursed);

    public static async Task<IReadOnlyList<BankExposure>> LoadAsync(ILoanApplicationRepository repository, string inn, Guid? except, DateTimeOffset now, CancellationToken ct, ILoanRepository? loans = null) =>
        From(await repository.ListByCompanyAsync(inn, ct), now, except, loans is null ? [] : await loans.ListByCompanyAsync(inn, ct));

    /// <param name="now">Просроченная неподписанная оферта — уже не обязательство банка.</param>
    /// <param name="loans">Кредиты по выданным заявкам: остаток, просрочка и закрытие берутся из них.</param>
    public static IReadOnlyList<BankExposure> From(IEnumerable<LoanApplication> applications, DateTimeOffset now, Guid? except = null, IReadOnlyList<Loan>? loans = null) =>
        applications.Where(a => a.Id != except && !a.OfferExpired(now)).Select(a => Exposure(a, LoanOf(a, loans))).OfType<BankExposure>().ToList();

    private static Loan? LoanOf(LoanApplication a, IReadOnlyList<Loan>? loans) => loans?.FirstOrDefault(l => l.ApplicationId == a.Id);

    private static BankExposure? Exposure(LoanApplication a, Loan? loan)
    {
        if (loan is { Status: LoanStatus.Closed }) return null;
        // Одобренные и выданные — тоже по стрессовой ставке: иначе после одобрения у клиента снова появлялся бы запас по DSCR
        if (Committed.Contains(a.Status))
        {
            if (a.Decision?.Offer is not { } offer) return null;
            var released = loan?.Tranches
                .Where(t => t.Status is TrancheStatus.Cancelled or TrancheStatus.Declined or TrancheStatus.Expired)
                .Sum(t => t.Amount) ?? 0m;
            var service = CreditPolicy.DebtService(ProductCatalog.Get(a.Product), a.Request, offer.Amount - released, offer.TermMonths);
            if (loan is null) return new BankExposure(a.Product, offer.Amount, service, "A-" + a.Number);
            // Платёж аннуитета с остатком не меняется. У овердрафта обязательство — весь лимит: клиент может занять его завтра.
            // Невыбранные транши тоже держат лимит, пока не выданы или не аннулированы
            var amount = ProductCatalog.Get(a.Product).IsRevolving ? loan.ApprovedAmount : loan.PrincipalOutstanding + loan.UndrawnAmount;
            return new BankExposure(a.Product, amount, service, "К-" + loan.Number, DaysPastDue: loan.DaysPastDue);
        }
        if (!IsOpen(a)) return null;
        // Решения ещё нет или клиент его не принял: контроферта — по её условиям, иначе по запросу;
        // платёж — по стрессовой ставке, как у новой заявки в DSCR
        var (requested, term) = a is { Status: ApplicationStatus.CounterOffer, Decision.Offer: { } counter }
            ? (counter.Amount, counter.TermMonths)
            : (a.Amount, a.TermMonths);
        var payment = CreditPolicy.DebtService(ProductCatalog.Get(a.Product), a.Request, requested, term);
        return new BankExposure(a.Product, requested, payment, "A-" + a.Number, InProgress: true);
    }

    /// <summary>Повторная заявка: открытая на тот же продукт или второй овердрафт, пока прежний не закрыт.</summary>
    public static LoanApplication? Duplicate(IEnumerable<LoanApplication> applications, ProductCode product, IReadOnlyList<Loan>? loans = null) =>
        applications.FirstOrDefault(a => a.Product == product && (IsOpen(a)
            || (product == ProductCode.Overdraft && a.Status == ApplicationStatus.Disbursed && LoanOf(a, loans) is not { Status: LoanStatus.Closed })));
}
