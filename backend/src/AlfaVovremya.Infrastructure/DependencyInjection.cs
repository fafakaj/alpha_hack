using AlfaVovremya.Application;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Application.Ai;
using AlfaVovremya.Infrastructure.Ai;
using AlfaVovremya.Infrastructure.Documents;
using AlfaVovremya.Infrastructure.External;
using AlfaVovremya.Infrastructure.Observability;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using Amazon.Runtime;
using Amazon.S3;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Polly.CircuitBreaker;

namespace AlfaVovremya.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration, bool runWorker = true, bool runJobs = true, bool measureBucket = true)
    {
        var objectState = configuration["Storage:Provider"]?.Trim().ToLowerInvariant() switch
        {
            null or "s3" => true,
            "postgres" => false,
            _ => throw new InvalidOperationException("Неизвестный Storage:Provider"),
        };
        services.Configure<PipelineOptions>(configuration.GetSection(PipelineOptions.Section));
        // Заявка читается одним запросом вместе с историей и документами: согласованный снимок агрегата,
        // а коллекции маленькие (десяток событий), так что декартово произведение не страшно
        if (objectState)
        {
            services.AddSingleton<IXmlRepository, S3XmlRepository>();
            services.AddSingleton<S3StateCache>();
            services.AddScoped<S3StateSession>();
            services.AddDbContext<AppDbContext>((sp, o) =>
            {
                var state = sp.GetRequiredService<S3StateSession>();
                o.UseSqlite(state.ConnectionString, sqlite => sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery))
                    .AddInterceptors([.. state.Interceptors, SqliteInvariantDecimals.Instance]);
            });
        }
        else
        {
            services.AddSingleton<IXmlRepository, DbXmlRepository>();
            var connectionString = configuration.GetConnectionString("Postgres")
                ?? throw new InvalidOperationException("Не задана строка подключения ConnectionStrings:Postgres");
            services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString, pg => pg.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery)));
        }
        services.AddScoped<ILoanApplicationRepository, EfLoanApplicationRepository>();
        services.Configure<DocumentStoreOptions>(configuration.GetSection(DocumentStoreOptions.Section));
        services.AddOptions<RetentionOptions>().Bind(configuration.GetSection(RetentionOptions.Section))
            .Validate(o => o.ClosedSnapshotDays > 0, "Срок хранения снимка должен быть положительным").ValidateOnStart();
        var documents = configuration.GetSection(DocumentStoreOptions.Section).Get<DocumentStoreOptions>() ?? new DocumentStoreOptions();
        if (objectState)
        {
            documents.Store = "s3";
            services.PostConfigure<DocumentStoreOptions>(o => o.Store = "s3");
        }
        if (documents.UseS3 || (documents.AccessKey.Length > 0 && documents.SecretKey.Length > 0))
        {
            services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client(documents.AccessKey, documents.SecretKey, new AmazonS3Config
            {
                ServiceURL = documents.ServiceUrl,
                ForcePathStyle = true,
                Timeout = TimeSpan.FromSeconds(10),
                // A retried conditional PUT can hide an accepted write behind a subsequent 412.
                MaxErrorRetry = objectState ? 0 : 1,
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            }));
            services.AddScoped<S3DocumentStore>();
        }
        if (documents.UseS3)
        {
            services.AddScoped<IDocumentStore>(sp => sp.GetRequiredService<S3DocumentStore>());
            services.AddScoped<DocumentMigration>();
            services.AddScoped<SnapshotArchive>();
            if (measureBucket)
            {
                services.AddSingleton<BucketUsageSampler>();
                services.AddHostedService(sp => sp.GetRequiredService<BucketUsageSampler>());
            }
            services.AddScoped<AlfaVovremya.Application.Pipeline.IOutboxHandler, DocumentSweepHandler>();
        }
        else
        {
            services.AddScoped<IDocumentStore, EfDocumentStore>();
        }
        services.AddScoped<AlfaVovremya.Application.Lending.ILoanRepository, EfLoanRepository>();
        services.AddScoped<AlfaVovremya.Application.Offers.IOfferRepository, EfOfferRepository>();
        services.AddScoped<IDraftCheckStore, DraftCheckStore>();
        services.AddScoped<IOutboxHandler, DraftCheckHandler>();
        services.AddScoped<DemoDraftChecks>();
        services.AddScoped<AlfaVovremya.Application.Autonomy.IAiActionRepository, EfAiActionRepository>();
        services.Configure<AlfaVovremya.Application.AiAgent.AiAgentOptions>(configuration.GetSection(AlfaVovremya.Application.AiAgent.AiAgentOptions.Section));
        services.Configure<AlfaVovremya.Application.Autonomy.AutonomyOptions>(configuration.GetSection(AlfaVovremya.Application.Autonomy.AutonomyOptions.Section));
        services.AddScoped<AlfaVovremya.Application.Agents.IAgentRepository, EfAgentRepository>();
        services.AddScoped<AlfaVovremya.Application.Agents.IAgentAgreementRepository, EfAgentAgreementRepository>();
        services.AddScoped<AlfaVovremya.Application.Notifications.INotificationRepository, EfNotificationRepository>();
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
        if (runWorker && configuration.GetValue("Pipeline:RunWorker", true))
            services.AddHostedService<OutboxWorker>();
        if (runJobs && configuration.GetValue("Pipeline:RunJobs", configuration.GetValue("Pipeline:RunWorker", true)))
        {
            services.AddHostedService<OutboxCleaner>();
            services.AddHostedService<LoanReconciler>();
            services.AddHostedService<LoanCalendar>();
            services.AddHostedService<OfferScheduler>();
            services.AddHostedService<DataRetentionJob>();
        }

        services.AddScoped<OpsMetricsCollector>();
        // Готовность: база обязательна; недоступные внешние системы — Degraded (ответ 200): конвейер переживает их сбой
        // сам (повторы, dead letter), и вывод экземпляра из балансировки только усугубил бы отказ
        var checks = services.AddHealthChecks();
        if (objectState) checks.AddCheck<S3StateHealthCheck>("application-state-s3", tags: ["ready"]);
        else checks.AddDbContextCheck<AppDbContext>("postgres", tags: ["ready"]);
        checks
            .AddCheck<ExternalSourcesHealthCheck>("mock-external", HealthStatus.Degraded, ["ready"])
            .AddCheck<DocumentStoreHealthCheck>("documents", HealthStatus.Degraded, ["ready"]);
        return services;
    }

    /// <summary>
    /// Внешние источники (ЕГРЮЛ, «Прозрачный бизнес», ГИР БО, БКИ, РКО) — HttpClient адаптера с устойчивостью.
    /// У каждого источника свой экземпляр pipeline: свой предохранитель, свои повторы. Отказ ЕГРЮЛ не размыкает БКИ.
    /// </summary>
    public static IHttpClientBuilder AddExternalSources(this IServiceCollection services, string baseUrl)
    {
        var circuits = new ExternalCircuits();
        services.AddSingleton(circuits);
        // Проверка готовности: без повторов и предохранителей — нужен честный ответ «доступен ли сервис сейчас»
        services.AddHttpClient(ExternalSourcesHealthCheck.Client, c =>
        {
            c.BaseAddress = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
            c.Timeout = TimeSpan.FromSeconds(2);
        });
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
                o.CircuitBreaker.OnOpened = args => Track(circuits, args.Context, CircuitState.Open);
                o.CircuitBreaker.OnHalfOpened = args => Track(circuits, args.Context, CircuitState.HalfOpen);
                o.CircuitBreaker.OnClosed = args => Track(circuits, args.Context, CircuitState.Closed);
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

    /// <summary>Состояние предохранителя — для /metrics: источник берём из запроса, на котором оно сменилось.</summary>
    private static ValueTask Track(ExternalCircuits circuits, ResilienceContext context, CircuitState state)
    {
        if (context.GetRequestMessage() is { } request) circuits.Set(SourceOf(request), state);
        return ValueTask.CompletedTask;
    }

    internal static string SourceOf(HttpRequestMessage request) =>
        request.RequestUri?.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "unknown";
}
