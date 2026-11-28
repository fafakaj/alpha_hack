using Microsoft.Extensions.Configuration;

namespace AlfaVovremya.Infrastructure.Collection;

internal sealed class PilotRoutingSettings
{
    public const string Model = "openai/gpt-4o-mini";
    public const string LocalModel = "qwen3:4b-instruct";
    public const int MaxInput = 2000;
    public const int MaxOutput = 320;
    public const int MaxDealTokens = 13_920;
    public const int MaxDailyTokens = 55_680;
    public int DealTokenLimit { get; init; } = MaxDealTokens;
    public int DailyTokenLimit { get; init; } = MaxDailyTokens;
    public const long UnitsPerRub = 1_000_000;
    public const long Budget = 600 * UnitsPerRub;
    public const string Section = "PilotModelRouting";

    public string? LedgerPath { get; init; }
    public int? GuaranteedGenerationLifetimeSeconds { get; init; }
    public bool PaidEnabled { get; init; }
    public string? ApiKey { get; init; }
    public string BaseUrl { get; init; } = "https://routerai.ru/api/v1/";
    public string? PaidModel { get; init; }
    public string? Currency { get; init; }
    // Operator-verified all-inclusive upper tariff, for this exact model and endpoint.
    public string? TariffVersion { get; init; }
    public DateTimeOffset TariffValidUntil { get; init; }
    public decimal InputRubPerMillion { get; init; }
    public decimal OutputRubPerMillion { get; init; }
    public decimal BillingUnitRub { get; init; }
    public decimal MinimumRub { get; init; }
    public string? LocalBaseUrl { get; init; }

    // Persist all price inputs required to reproduce the reservation, including rounding.
    public string TariffSnapshot() => System.Text.Json.JsonSerializer.Serialize(new
    {
        PaidModel, Currency, TariffVersion, TariffValidUntil, InputRubPerMillion,
        OutputRubPerMillion, BillingUnitRub, MinimumRub
    });

    public static PilotRoutingSettings Read(IConfiguration config) =>
        config.GetSection(Section).Get<PilotRoutingSettings>() ?? new();

    public long UpperCost(int input, DateTimeOffset now)
    {
        if (!PaidEnabled || BaseUrl != "https://routerai.ru/api/v1/" || PaidModel != Model || Currency != "RUB" || string.IsNullOrWhiteSpace(ApiKey)
            || ApiKey.Length > 4096 || ApiKey.Any(c => c <= ' ' || c >= 127)
            || string.IsNullOrWhiteSpace(TariffVersion) || TariffVersion.Length > 100 || now >= TariffValidUntil
            || InputRubPerMillion is <= 0 or > 1_000_000 || OutputRubPerMillion is <= 0 or > 1_000_000
            || BillingUnitRub is < 0.000001m or > 600 || MinimumRub is < 0 or > 600)
            return 0;
        decimal RoundComponent(decimal rub) => decimal.Ceiling(rub / BillingUnitRub) * BillingUnitRub;
        var rub = Math.Max(RoundComponent(MinimumRub), RoundComponent(input * InputRubPerMillion / UnitsPerRub)
            + RoundComponent(MaxOutput * OutputRubPerMillion / UnitsPerRub));
        return (long)decimal.Ceiling(rub * UnitsPerRub);
    }

    public Uri? LocalEndpoint() => Uri.TryCreate(LocalBaseUrl, UriKind.Absolute, out var u)
        && u.Scheme == "http" && u.Host is "localhost" or "127.0.0.1" or "[::1]" or "ollama"
        && u is { Port: 11434, AbsolutePath: "/", Query.Length: 0, UserInfo.Length: 0, Fragment.Length: 0 }
        ? new Uri(u, "api/chat") : null;
}
