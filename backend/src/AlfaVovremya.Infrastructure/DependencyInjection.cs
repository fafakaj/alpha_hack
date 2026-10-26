using AlfaVovremya.Application;
using AlfaVovremya.Application.Ai;
using AlfaVovremya.Infrastructure.Ai;
using AlfaVovremya.Infrastructure.External;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace AlfaVovremya.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("Не задана строка подключения ConnectionStrings:Postgres");

        services.Configure<PipelineOptions>(configuration.GetSection(PipelineOptions.Section));
        // Заявка читается одним запросом вместе с историей и документами: согласованный снимок агрегата,
        // а коллекции маленькие (десяток событий), так что декартово произведение не страшно
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery)));
        services.AddScoped<ILoanApplicationRepository, EfLoanApplicationRepository>();
        services.AddScoped<IDocumentStore, EfDocumentStore>();
        services.AddScoped<AlfaVovremya.Application.Feed.IFeedRepository, EfFeedRepository>();

        services.AddExternalSources(configuration["External:BaseUrl"] ?? "http://localhost:5080/");

        var ai = configuration.GetSection(AiOptions.Section);
        services.Configure<AiOptions>(ai);
        var aiBaseUrl = ai["BaseUrl"];
        if (!string.IsNullOrWhiteSpace(aiBaseUrl))
        {
            // Без стандартного retry: повтор долгого запроса к LLM на CPU только удвоит ожидание
            services.AddHttpClient<OllamaLlmClient>(c =>
            {
                c.BaseAddress = new Uri(aiBaseUrl.EndsWith('/') ? aiBaseUrl : aiBaseUrl + "/");
                c.Timeout = Timeout.InfiniteTimeSpan;
            });
            services.Replace(ServiceDescriptor.Singleton<ILlmClient>(sp => sp.GetRequiredService<OllamaLlmClient>()));
        }

        // Порядок важен: сначала миграции, затем worker (и сидеры Api, которые регистрируются позже)
        if (configuration.GetValue("Database:MigrateOnStartup", true))
            services.AddHostedService<DatabaseMigrator>();
        if (configuration.GetValue("Pipeline:RunWorker", true))
        {
            services.AddHostedService<OutboxWorker>();
            services.AddHostedService<OutboxCleaner>();
        }

        services.AddHealthChecks().AddDbContextCheck<AppDbContext>("postgres", tags: ["ready"]);
        return services;
    }

    /// <summary>
    /// Внешние источники (ЕГРЮЛ, «Прозрачный бизнес», ГИР БО, БКИ, РКО) — HttpClient адаптера с устойчивостью.
    /// У каждого источника свой экземпляр pipeline: свой предохранитель, свои повторы. Отказ ЕГРЮЛ не размыкает БКИ.
    /// </summary>
    public static IHttpClientBuilder AddExternalSources(this IServiceCollection services, string baseUrl)
    {
        var client = services.AddHttpClient<IBorrowerDataGateway, MockExternalGateway>(c =>
        {
            c.BaseAddress = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
        });
        client.AddStandardResilienceHandler(o =>
            {
                o.Retry.MaxRetryAttempts = 2;
                o.Retry.Delay = TimeSpan.FromMilliseconds(200);
                // Повторяем только то, что можно повторить без последствий (см. CanRepeat)
                var transient = o.Retry.ShouldHandle;
                o.Retry.ShouldHandle = args => args.Context.GetRequestMessage() is { } request && !CanRepeat(request)
                    ? PredicateResult.False()
                    : transient(args);
                o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(2);
                o.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(8);
                o.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(10);
                // По умолчанию нужно 100 вызовов за окно — последовательный конвейер столько не делает, и CB не размыкался бы
                o.CircuitBreaker.MinimumThroughput = 5;
                o.CircuitBreaker.FailureRatio = 0.5;
                o.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(5);
            })
            // Ключ — источник (первый сегмент пути: egrul, pb, girbo, bki, rko), без ИНН: ключ попадает в метрики и логи
            .SelectPipelineBy(_ => request => SourceOf(request));
        return client;
    }

    private const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>
    /// GET и HEAD повторяем всегда. POST — только с ключом идемпотентности: полный запрос в БКИ отражается
    /// в кредитной истории, и повтор без ключа оставил бы клиенту лишний запрос. Конвейер повторит шаг сам позже.
    /// </summary>
    internal static bool CanRepeat(HttpRequestMessage request) =>
        request.Method == HttpMethod.Get || request.Method == HttpMethod.Head || request.Headers.Contains(IdempotencyKeyHeader);

    internal static string SourceOf(HttpRequestMessage request) =>
        request.RequestUri?.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "unknown";
}
