using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;

namespace AlfaVovremya.Application.Metrics;

/// <summary>
/// Показатели агента. Sent — заявки, отправленные клиенту (черновики, которые клиент не видел, банк не считает);
/// Confirmed — подтвердил и отправил в банк; Returned — хотя бы раз вернул на доработку; Declined — отклонил или отозвал доступ до банка.
/// Доли: Conversion = Confirmed / Sent, ReturnRate = Returned / Sent, RejectionRate = отказы банка / решения.
/// </summary>
public sealed record AgentStats(
    string AgentId,
    string Agent,
    string Organization,
    int Sent,
    int Confirmed,
    int Returned,
    int Declined,
    int Waiting,
    int Decided,
    int Approved,
    int Rejected,
    int Disbursed,
    decimal DisbursedVolume,
    decimal Commission,
    double? Conversion,
    double? ReturnRate,
    double? RejectionRate,
    DecisionTiming ToConfirm);

/// <summary>Агентский канал: итог и строки по агентам. Направленность — качество: много возвратов или отказов видно сразу.</summary>
public sealed record AgentChannelStats(AgentStats Total, IReadOnlyList<AgentStats> Agents);

public static class AgentChannelMetrics
{
    public static AgentChannelStats Of(IReadOnlyList<LoanApplication> applications, IReadOnlyList<AgentCommission> commissions, IReadOnlyDictionary<Guid, decimal> disbursements)
    {
        var sent = applications.Where(a => a.Channel == ApplicationChannel.Agent && a.VisibleToClient).ToList();
        var agents = sent
            .GroupBy(a => a.AgentId!)
            .Select(g =>
            {
                var last = g.MaxBy(a => a.CreatedAt)!;
                return Stats(g.Key, last.AgentName!, last.AgentOrganization!, g.ToList(), commissions.Where(c => c.AgentId == g.Key), disbursements);
            })
            .OrderByDescending(a => a.Confirmed)
            .ThenBy(a => a.Agent, StringComparer.Ordinal)
            .ToList();
        return new AgentChannelStats(Stats("", "Все агенты", "", sent, commissions, disbursements), agents);
    }

    private static AgentStats Stats(string id, string name, string organization, IReadOnlyList<LoanApplication> sent, IEnumerable<AgentCommission> commissions, IReadOnlyDictionary<Guid, decimal> disbursements)
    {
        var confirmed = sent.Where(a => a.SubmittedAt is not null).ToList();
        var returned = sent.Count(a => a.History.Any(h => h is { From: ApplicationStatus.AwaitingClient, To: ApplicationStatus.Draft, Role: ActorRole.Client }));
        var declined = sent.Count(a => a.SubmittedAt is null && a.History.Any(h => h is { To: ApplicationStatus.Cancelled, Role: ActorRole.Client }));
        var decided = confirmed.Where(a => PilotMetricsService.DecidedAt(a) is not null).ToList();
        var rejected = decided.Count(a => a.Status == ApplicationStatus.Rejected);
        var disbursed = confirmed.Where(a => a.Status == ApplicationStatus.Disbursed).ToList();
        return new AgentStats(
            id, name, organization,
            sent.Count,
            confirmed.Count,
            returned,
            declined,
            sent.Count(a => a.Status == ApplicationStatus.AwaitingClient),
            decided.Count,
            decided.Count(a => a.History.Any(h => h.To is ApplicationStatus.Approved or ApplicationStatus.CounterOffer)),
            rejected,
            disbursed.Count,
            disbursed.Sum(a => disbursements.GetValueOrDefault(a.Id)),
            commissions.Sum(c => c.Amount),
            PilotMetricsService.Share(confirmed.Count, sent.Count),
            PilotMetricsService.Share(returned, sent.Count),
            PilotMetricsService.Share(rejected, decided.Count),
            PilotMetricsService.TimingOf(confirmed.Select(a => (a.SubmittedAt!.Value - FirstSent(a)).TotalSeconds)));
    }

    /// <summary>Время до подтверждения — от первой отправки клиенту: возвраты на доработку в него входят.</summary>
    private static DateTimeOffset FirstSent(LoanApplication a) => a.History.Where(h => h.To == ApplicationStatus.AwaitingClient).Min(h => h.At);
}
