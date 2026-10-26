using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AlfaVovremya.Infrastructure.Observability;

/// <summary>Готовность внешних систем (в прототипе — mock-external): отвечает ли сервис на /health.</summary>
public sealed class ExternalSourcesHealthCheck(IHttpClientFactory http) : IHealthCheck
{
    public const string Client = "external-health";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            using var response = await http.CreateClient(Client).GetAsync("health", ct);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy("mock-external отвечает")
                : new HealthCheckResult(context.Registration.FailureStatus, $"mock-external ответил {(int)response.StatusCode}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, "mock-external недоступен", ex);
        }
    }
}
