using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Products;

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

    /// <summary>За транш: сколько добавилось к вознаграждению за всё выданное. Сумма по траншам равна одной выдаче, потолок — на заявку.</summary>
    public static decimal ForTranche(decimal disbursedBefore, decimal amount) => Calculate(disbursedBefore + amount) - Calculate(disbursedBefore);
}

/// <summary>Вознаграждение агента: после выдачи, одно на заявку или на каждый её транш (уникальность по заявке и траншу — и в БД).</summary>
public sealed class AgentCommission
{
    private AgentCommission() => AgentId = string.Empty; // для EF Core

    public Guid Id { get; private set; }
    public Guid ApplicationId { get; private set; }
    public string AgentId { get; private set; }

    /// <summary>Номер транша; у выдачи одной суммой — 1.</summary>
    public int TrancheNo { get; private set; } = 1;

    /// <summary>Сумма фактической выдачи или выборки из лимита.</summary>
    public decimal BaseAmount { get; private set; }
    public decimal Rate { get; private set; }
    public decimal Amount { get; private set; }
    public DateTimeOffset AccruedAt { get; private set; }

    /// <summary>Вознаграждение по выданной заявке; null — заявка не от агента или ещё не выдана.</summary>
    public static AgentCommission? For(LoanApplication application, DateTimeOffset now)
    {
        if (application.Product == ProductCode.Overdraft ||
            application is not { Status: ApplicationStatus.Disbursed, AgentId: { } agent, Decision.Offer: { } offer }) return null;
        return new AgentCommission
        {
            Id = Guid.CreateVersion7(now),
            ApplicationId = application.Id,
            AgentId = agent,
            BaseAmount = offer.Tranches is { Count: > 0 } plan ? plan[0].Amount : offer.Amount,
            Rate = CommissionPolicy.Rate,
            Amount = CommissionPolicy.Calculate(offer.Tranches is { Count: > 0 } first ? first[0].Amount : offer.Amount),
            AccruedAt = now,
        };
    }

    public static AgentCommission ForDraw(Guid applicationId, string agentId, Guid operationId, int drawNo,
        decimal drawnBefore, decimal amount, DateTimeOffset at) => new()
    {
        Id = operationId,
        ApplicationId = applicationId,
        AgentId = agentId,
        TrancheNo = drawNo,
        BaseAmount = amount,
        Rate = CommissionPolicy.Rate,
        Amount = CommissionPolicy.ForTranche(drawnBefore, amount),
        AccruedAt = at,
    };

    /// <summary>Вознаграждение за следующий выданный транш; null — заявка не от агента.</summary>
    public static AgentCommission? For(Lending.Loan loan, Lending.Tranche tranche, DateTimeOffset now)
    {
        if (loan.AgentId is not { } agent) return null;
        var before = loan.Tranches.Where(t => t.No < tranche.No && t.DisbursedOn is not null).Sum(t => t.Amount);
        return new AgentCommission
        {
            Id = Guid.CreateVersion7(now),
            ApplicationId = loan.ApplicationId,
            AgentId = agent,
            TrancheNo = tranche.No,
            BaseAmount = tranche.Amount,
            Rate = CommissionPolicy.Rate,
            Amount = CommissionPolicy.ForTranche(before, tranche.Amount),
            AccruedAt = now,
        };
    }
}
