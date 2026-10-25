using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Application.Applications;

/// <summary>
/// Собственные обязательства клиента в нашем банке: одобренные и выданные продукты. В бюро их ещё нет,
/// поэтому без этого учёта лимиты складывались бы, а DSCR по новой заявке был бы завышен.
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

    /// <summary>Заявка ещё не завершена: повторная заявка на тот же продукт была бы дублем.</summary>
    public static bool IsOpen(LoanApplication a) =>
        a.Status is not (ApplicationStatus.Rejected or ApplicationStatus.Cancelled or ApplicationStatus.Disbursed);

    public static async Task<IReadOnlyList<BankExposure>> LoadAsync(ILoanApplicationRepository repository, string inn, Guid? except, CancellationToken ct) =>
        From(await repository.ListByCompanyAsync(inn, ct), except);

    public static IReadOnlyList<BankExposure> From(IEnumerable<LoanApplication> applications, Guid? except = null) =>
        applications
            .Where(a => a.Id != except && Committed.Contains(a.Status) && a.Decision?.Offer is not null)
            .Select(a => new BankExposure(a.Product, a.Decision!.Offer!.Amount, CreditPolicy.DebtService(ProductCatalog.Get(a.Product), a.Decision.Offer), "A-" + a.Number))
            .ToList();

    /// <summary>Повторная заявка: открытая на тот же продукт или второй овердрафт при действующем.</summary>
    public static LoanApplication? Duplicate(IEnumerable<LoanApplication> applications, ProductCode product) =>
        applications.FirstOrDefault(a => a.Product == product && (IsOpen(a) || (product == ProductCode.Overdraft && a.Status == ApplicationStatus.Disbursed)));
}
