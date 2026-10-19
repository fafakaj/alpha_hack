using System.Net;
using System.Net.Http.Json;
using AlfaVovremya.Application;
using AlfaVovremya.Domain.Borrowers;
using Microsoft.Extensions.Logging;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace AlfaVovremya.Infrastructure.External;

/// <summary>
/// Адаптер к внешним системам (в прототипе — сервис mock-external). Устойчивость (retry, timeout,
/// circuit breaker) навешана на HttpClient в DI; здесь — маппинг ошибок в доменное «источник недоступен».
/// Замена на реальные ЕГРЮЛ/БКИ = новый адаптер того же порта, домен не меняется.
/// </summary>
public sealed class MockExternalGateway(HttpClient http, ILogger<MockExternalGateway> logger) : IBorrowerDataGateway
{
    public async Task<IReadOnlyList<CompanySummary>> ListDemoCompaniesAsync(CancellationToken ct) =>
        await CallAsync("Реестр демо-компаний", () => http.GetFromJsonAsync<List<CompanySummary>>("registry/companies", Json.Options, ct)) ?? [];

    public async Task<CompanyRegistration?> FindRegistrationAsync(string inn, CancellationToken ct)
    {
        return await CallAsync("ЕГРЮЛ/ЕГРИП", async () =>
        {
            using var response = await http.GetAsync($"egrul/{inn}", ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<CompanyRegistration>(Json.Options, ct);
        });
    }

    public async Task<AccountProfile> GetAccountProfileAsync(string inn, CancellationToken ct) =>
        await CallAsync("РКО", () => http.GetFromJsonAsync<AccountProfile>($"rko/{inn}/profile", Json.Options, ct))
        ?? throw new ExternalSourceUnavailableException("РКО");

    public async Task<EnrichmentSnapshot> CollectAsync(string inn, BureauRequestKind bureauRequest, CancellationToken ct)
    {
        // Источники независимы — запрашиваем параллельно
        var registration = CallAsync("ЕГРЮЛ/ЕГРИП", () => http.GetFromJsonAsync<CompanyRegistration>($"egrul/{inn}", Json.Options, ct));
        var flags = CallAsync("«Прозрачный бизнес»", () => http.GetFromJsonAsync<RiskFlags>($"pb/{inn}", Json.Options, ct));
        var statements = CallAsync("ГИР БО", () => http.GetFromJsonAsync<FinancialStatements>($"girbo/{inn}", Json.Options, ct));
        var account = CallAsync("РКО", () => http.GetFromJsonAsync<AccountProfile>($"rko/{inn}/profile", Json.Options, ct));
        var bureau = CallAsync("БКИ", async () =>
        {
            using var response = await http.PostAsJsonAsync("bki/reports", new { inn, kind = bureauRequest }, Json.Options, ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<BureauReport>(Json.Options, ct);
        });
        await Task.WhenAll(registration, flags, statements, account, bureau);

        return new EnrichmentSnapshot(
            await registration ?? throw new ExternalSourceUnavailableException("ЕГРЮЛ/ЕГРИП"),
            await flags ?? throw new ExternalSourceUnavailableException("«Прозрачный бизнес»"),
            await statements ?? throw new ExternalSourceUnavailableException("ГИР БО"),
            await bureau ?? throw new ExternalSourceUnavailableException("БКИ"),
            await account ?? throw new ExternalSourceUnavailableException("РКО"),
            DateTimeOffset.UtcNow);
    }

    private async Task<T?> CallAsync<T>(string source, Func<Task<T?>> call)
    {
        try
        {
            return await call();
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutRejectedException or BrokenCircuitException or TaskCanceledException)
        {
            logger.LogWarning("Источник {Source} недоступен: {Error}", source, ex.Message);
            throw new ExternalSourceUnavailableException(source, ex);
        }
    }
}
