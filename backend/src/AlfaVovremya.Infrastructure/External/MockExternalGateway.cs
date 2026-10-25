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

    public async Task<EnrichmentSnapshot> CollectAsync(string inn, BureauRequestKind bureauRequest, CancellationToken ct, EnrichmentParts? known = null)
    {
        known ??= new EnrichmentParts();
        // Источники независимы — запрашиваем параллельно и только те, что ещё не ответили
        var registration = Part(known.Registration, "ЕГРЮЛ/ЕГРИП", () => http.GetFromJsonAsync<CompanyRegistration>($"egrul/{inn}", Json.Options, ct));
        var flags = Part(known.Flags, "«Прозрачный бизнес»", () => http.GetFromJsonAsync<RiskFlags>($"pb/{inn}", Json.Options, ct));
        var statements = Part(known.Statements, "ГИР БО", () => http.GetFromJsonAsync<FinancialStatements>($"girbo/{inn}", Json.Options, ct));
        var account = Part(known.Account, "РКО", () => http.GetFromJsonAsync<AccountProfile>($"rko/{inn}/profile", Json.Options, ct));
        var sme = Part(known.Sme, "Реестр МСП", () => http.GetFromJsonAsync<SmeRegistryEntry>($"rmsp/{inn}", Json.Options, ct));
        var bureau = Part(known.Bureau, "БКИ", async () =>
        {
            using var response = await http.PostAsJsonAsync("bki/reports", new { inn, kind = bureauRequest }, Json.Options, ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<BureauReport>(Json.Options, ct);
        });
        var all = new Task[] { registration, flags, statements, account, sme, bureau };
        try
        {
            await Task.WhenAll(all);
        }
        catch (ExternalSourceUnavailableException)
        {
            // Сохраняем то, что успели получить: повтор не будет заново запрашивать БКИ и остальных
            var obtained = new EnrichmentParts(Ok(registration), Ok(flags), Ok(statements), Ok(bureau), Ok(account), Ok(sme));
            var failed = all.First(t => t.IsFaulted).Exception!.InnerException as ExternalSourceUnavailableException;
            throw new ExternalSourceUnavailableException(failed?.SourceName ?? "Внешний источник", failed, obtained);
        }

        return new EnrichmentSnapshot(
            await registration ?? throw new ExternalSourceUnavailableException("ЕГРЮЛ/ЕГРИП"),
            await flags ?? throw new ExternalSourceUnavailableException("«Прозрачный бизнес»"),
            await statements ?? throw new ExternalSourceUnavailableException("ГИР БО"),
            await bureau ?? throw new ExternalSourceUnavailableException("БКИ"),
            await account ?? throw new ExternalSourceUnavailableException("РКО"),
            DateTimeOffset.UtcNow,
            await sme);
    }

    private Task<T?> Part<T>(T? known, string source, Func<Task<T?>> call) where T : class =>
        known is not null ? Task.FromResult<T?>(known) : CallAsync(source, call);

    private static T? Ok<T>(Task<T?> task) where T : class => task.IsCompletedSuccessfully ? task.Result : null;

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
