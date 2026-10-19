using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Scoring;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Application;

/// <summary>
/// Банк считает дни по Москве (UTC+3, без перехода на летнее время), независимо от часового пояса сервера/контейнера.
/// </summary>
public sealed class MoscowTimeProvider : TimeProvider
{
    private static readonly TimeZoneInfo Msk = TimeZoneInfo.CreateCustomTimeZone("MSK", TimeSpan.FromHours(3), "Москва", "MSK");

    public override TimeZoneInfo LocalTimeZone => Msk;
}

public static class DependencyInjection
{
    public static IServiceCollection AddApplicationLayer(this IServiceCollection services)
    {
        services.AddSingleton<TimeProvider>(new MoscowTimeProvider());
        services.AddSingleton<CashflowForecaster>();
        services.AddSingleton<DecisionEngine>();
        services.AddSingleton<DocumentPolicy>();
        services.AddScoped<LoanApplicationService>();
        services.AddScoped<CompanyInsightsService>();
        services.AddScoped<PipelineProcessor>();
        return services;
    }
}
