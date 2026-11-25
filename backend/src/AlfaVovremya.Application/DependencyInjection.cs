using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Ai;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Feed;
using AlfaVovremya.Application.Metrics;
using AlfaVovremya.Application.Notifications;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Application.Recommendations;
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
        // Агентский канал. Каталог агентов — заглушка до задачи A4
        services.AddSingleton<IAgentDirectory, StubAgentDirectory>();
        services.AddScoped<AgentMandateService>();
        services.AddScoped<AgentDraftService>();
        // Проверки черновика: новый гейт — класс и строка здесь
        services.AddScoped<DraftChecks.IDraftGate, DraftChecks.ClientActiveGate>();
        services.AddScoped<DraftChecks.IDraftGate, DraftChecks.MandateValidGate>();
        services.AddScoped<DraftChecks.IDraftGate, DraftChecks.TermsAllowedGate>();
        services.AddScoped<DraftChecks.IDraftGate, DraftChecks.NoDuplicateGate>();
        services.AddScoped<DraftChecks.IDraftGate, DraftChecks.DocsReadyGate>();
        services.AddScoped<DraftChecks.IDraftGate, DraftChecks.TurnoverKnownGate>();
        services.AddScoped<DraftChecks.IDraftGate, DraftChecks.DataFreshGate>();
        services.AddScoped<DraftChecks.IDraftGate, DraftChecks.OfferMatchGate>();
        services.AddScoped<DraftChecks.DraftCheckService>();
        services.AddScoped<IOutboxHandler, DraftChecks.DraftCheckHandler>();
        services.AddOptions<Autonomy.AutonomyOptions>();
        services.AddScoped<Autonomy.AgentAutopilot>();
        services.AddScoped<NotificationService>();
        services.AddSingleton<SoftCheckCache>();
        services.AddScoped<CompanyInsightsService>();
        services.AddScoped<NeedParser>();
        services.AddScoped<ProductRecommender>();
        services.AddScoped<PipelineProcessor>();
        services.AddScoped<IOutboxHandler, PipelineHandler>();
        services.AddScoped<AlfaVovremya.Application.Lending.LoanSignalService>();
        services.AddScoped<AlfaVovremya.Application.Lending.LoanService>();
        services.AddScoped<IOutboxHandler, AlfaVovremya.Application.Lending.LoanDayHandler>();
        services.AddSingleton(new RadarControlGroup());
        services.AddScoped<AlfaVovremya.Application.Offers.OfferScanner>();
        services.AddScoped<AlfaVovremya.Application.Offers.OfferService>();
        services.AddScoped<IOutboxHandler, AlfaVovremya.Application.Offers.OfferScanHandler>();
        services.AddScoped<FeedService>();
        services.AddScoped<PilotMetricsService>();

        // ИИ: агент с инструментами + объяснения. LLM по умолчанию выключена (режим правил),
        // Infrastructure подменяет ILlmClient на Ollama, если задан Ai:BaseUrl.
        services.AddSingleton<ILlmClient, DisabledLlmClient>();
        services.AddScoped<IAssistantTool, CashflowTool>();
        services.AddScoped<IAssistantTool, SimulateTool>();
        services.AddScoped<IAssistantTool, ProductsTool>();
        services.AddScoped<IAssistantTool, ApplicationsTool>();
        services.AddScoped<IAssistantTool, PrepareApplicationTool>();
        services.AddScoped<IAssistantTool, OffersTool>();
        services.AddSingleton<IAssistantToolRunner, ScopedToolRunner>();
        services.AddSingleton<AiGateMetrics>();
        services.AddScoped<CreditAssistant>();
        services.AddMemoryCache();
        services.AddScoped<DecisionExplainer>();
        services.AddScoped<UnderwriterCopilot>();
        services.AddScoped<AgentCopilot>();
        return services;
    }
}
