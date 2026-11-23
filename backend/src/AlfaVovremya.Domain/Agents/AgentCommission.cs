using AlfaVovremya.Domain.Applications;

namespace AlfaVovremya.Domain.Agents;

/// <summary>
/// Модель вознаграждения — ГИПОТЕЗА, не тариф банка. Одна доля для всех продуктов и ставок:
/// агенту не выгодно продавать клиенту более дорогой кредит.
/// </summary>
public static class CommissionPolicy
{
    public const decimal Rate = 0.005m;
    public const decimal MaxAmount = 150_000m;

    public static decimal Calculate(decimal disbursed) =>
        Math.Min(MaxAmount, Math.Round(disbursed * Rate, 2, MidpointRounding.AwayFromZero));
}

/// <summary>Вознаграждение агента: одно на заявку, начисляется после выдачи (уникальность по заявке — и в БД).</summary>
public sealed class AgentCommission
{
    private AgentCommission() => AgentId = string.Empty; // для EF Core

    public Guid Id { get; private set; }
    public Guid ApplicationId { get; private set; }
    public string AgentId { get; private set; }

    /// <summary>Выданная сумма (у овердрафта — лимит), от неё считается вознаграждение.</summary>
    public decimal BaseAmount { get; private set; }
    public decimal Rate { get; private set; }
    public decimal Amount { get; private set; }
    public DateTimeOffset AccruedAt { get; private set; }

    /// <summary>Вознаграждение по выданной заявке; null — заявка не от агента или ещё не выдана.</summary>
    public static AgentCommission? For(LoanApplication application, DateTimeOffset now)
    {
        if (application is not { Status: ApplicationStatus.Disbursed, AgentId: { } agent, Decision.Offer: { } offer }) return null;
        return new AgentCommission
        {
            Id = Guid.CreateVersion7(now),
            ApplicationId = application.Id,
            AgentId = agent,
            BaseAmount = offer.Amount,
            Rate = CommissionPolicy.Rate,
            Amount = CommissionPolicy.Calculate(offer.Amount),
            AccruedAt = now,
        };
    }
}
