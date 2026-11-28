using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;

namespace AlfaVovremya.Domain.Lending;

/// <summary>
/// Возврат клиенту за подачу через ИИ-ассистента — ГИПОТЕЗА пилота, не тариф банка.
/// Банк не платит агенту-посреднику (<see cref="CommissionPolicy"/>) и на время акции отдаёт эту же долю клиенту:
/// та же ставка, тот же потолок, та же база (выданная сумма, по траншам — нарастающим итогом).
/// </summary>
public static class CashbackPolicy
{
    public const decimal Rate = CommissionPolicy.Rate;
    public const decimal MaxAmount = CommissionPolicy.MaxAmount;

    public static decimal Calculate(decimal disbursed, decimal rate) =>
        Math.Min(MaxAmount, Math.Round(disbursed * rate, 2, MidpointRounding.AwayFromZero));

    /// <summary>За транш: сколько добавилось к возврату за всё выданное. Потолок — на заявку.</summary>
    public static decimal ForTranche(decimal disbursedBefore, decimal amount, decimal rate) =>
        Calculate(disbursedBefore + amount, rate) - Calculate(disbursedBefore, rate);
}

/// <summary>Начисленный возврат: после выдачи, один на заявку или на каждый её транш (уникальность по заявке и траншу — и в БД).</summary>
public sealed class ClientCashback
{
    private ClientCashback() => CompanyInn = string.Empty; // для EF Core

    public Guid Id { get; private set; }
    public Guid ApplicationId { get; private set; }
    public string CompanyInn { get; private set; }

    /// <summary>Номер транша; у выдачи одной суммой — 1.</summary>
    public int TrancheNo { get; private set; } = 1;

    public decimal BaseAmount { get; private set; }
    public decimal Rate { get; private set; }
    public decimal Amount { get; private set; }
    public DateTimeOffset AccruedAt { get; private set; }

    /// <summary>Возврат по выданной заявке; null — возврат не обещан или заявка ещё не выдана.</summary>
    public static ClientCashback? For(LoanApplication application, DateTimeOffset now)
    {
        if (application is not { Status: ApplicationStatus.Disbursed, CashbackRate: { } rate, Decision.Offer: { } offer }) return null;
        var disbursed = offer.Tranches is { Count: > 0 } plan ? plan[0].Amount : offer.Amount;
        return Create(application, 1, disbursed, rate, CashbackPolicy.Calculate(disbursed, rate), now);
    }

    /// <summary>Возврат за следующий выданный транш; null — возврат по заявке не обещан.</summary>
    public static ClientCashback? For(LoanApplication application, Loan loan, Tranche tranche, DateTimeOffset now)
    {
        if (application.CashbackRate is not { } rate || loan.ApplicationId != application.Id) return null;
        var before = loan.Tranches.Where(t => t.No < tranche.No && t.DisbursedOn is not null).Sum(t => t.Amount);
        return Create(application, tranche.No, tranche.Amount, rate, CashbackPolicy.ForTranche(before, tranche.Amount, rate), now);
    }

    private static ClientCashback Create(LoanApplication application, int trancheNo, decimal baseAmount, decimal rate, decimal amount, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        ApplicationId = application.Id,
        CompanyInn = application.CompanyInn,
        TrancheNo = trancheNo,
        BaseAmount = baseAmount,
        Rate = rate,
        Amount = amount,
        AccruedAt = now,
    };
}
