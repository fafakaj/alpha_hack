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

namespace AlfaVovremya.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("Не задана строка подключения ConnectionStrings:Postgres");

        services.Configure<PipelineOptions>(configuration.GetSection(PipelineOptions.Section));
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));
        services.AddScoped<ILoanApplicationRepository, EfLoanApplicationRepository>();
        services.AddScoped<IDocumentStore, Feed.EfDocumentStore>();
        services.AddScoped<Feed.EfFeedStore>();
        services.AddScoped<Application.Feed.IFeedStore>(sp => sp.GetRequiredService<Feed.EfFeedStore>());
        services.AddScoped<Application.Backoffice.IFeedAnalytics>(sp => sp.GetRequiredService<Feed.EfFeedStore>());

        var externalBaseUrl = configuration["External:BaseUrl"] ?? "http://localhost:5080/";
        services.AddHttpClient<IBorrowerDataGateway, MockExternalGateway>(c =>
            {
                c.BaseAddress = new Uri(externalBaseUrl.EndsWith('/') ? externalBaseUrl : externalBaseUrl + "/");
            })
            .AddStandardResilienceHandler(o =>
            {
                o.Retry.MaxRetryAttempts = 2;
                o.Retry.Delay = TimeSpan.FromMilliseconds(200);
                o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(2);
                o.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(8);
                o.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(10);
                // По умолчанию нужно 100 вызовов за окно — последовательный конвейер столько не делает, и CB не размыкался бы
                o.CircuitBreaker.MinimumThroughput = 5;
                o.CircuitBreaker.FailureRatio = 0.5;
                o.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(5);
            });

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

        if (configuration.GetValue("Pipeline:RunWorker", true))
            services.AddHostedService<OutboxWorker>();

        services.AddHealthChecks().AddDbContextCheck<AppDbContext>("postgres", tags: ["ready"]);
        return services;
    }
}
