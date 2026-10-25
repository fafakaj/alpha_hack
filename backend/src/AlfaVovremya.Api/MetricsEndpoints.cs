using AlfaVovremya.Application.Metrics;

namespace AlfaVovremya.Api;

/// <summary>Управленческие метрики пилота для банка — по данным конвейера и событиям ленты.</summary>
public static class MetricsEndpoints
{
    public static void MapMetricsApi(this RouteGroupBuilder api)
    {
        api.MapGet("/backoffice/metrics", (PilotMetricsService s, CancellationToken ct) => s.CollectAsync(ct))
            .WithTags("Бэк-офис")
            .RequireAuthorization(BackofficeAuth.StaffPolicy)
            .WithSummary("Метрики пилота: воронка по каналам, доля автоматических решений, время до решения, одобрение, отказы по причинам, заявки, требующие внимания");
    }
}
