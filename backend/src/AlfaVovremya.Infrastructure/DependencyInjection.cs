using AlfaVovremya.Application;
using AlfaVovremya.Infrastructure.External;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
                o.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(5);
            });

        if (configuration.GetValue("Pipeline:RunWorker", true))
            services.AddHostedService<OutboxWorker>();

        services.AddHealthChecks().AddDbContextCheck<AppDbContext>("postgres", tags: ["ready"]);
        return services;
    }
}
