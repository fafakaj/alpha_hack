using AlfaVovremya.Application;
using AlfaVovremya.Infrastructure;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using AlfaVovremya.TestKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Testcontainers.PostgreSql;

namespace AlfaVovremya.Integration.Tests;

/// <summary>
/// Настоящий PostgreSQL в контейнере (тот же образ, что в docker-compose.yml) и миграции из Infrastructure.
/// Контейнер один на все тесты коллекции, перед каждым тестом таблицы очищаются.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17.11-alpine").Build();

    public string ConnectionString => _postgres.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();
        await using var services = CreateServices(new FixedTimeProvider());
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    }

    public async ValueTask DisposeAsync() => await _postgres.DisposeAsync();

    /// <summary>
    /// DI как у Api (AddApplicationLayer + AddInfrastructure), но со своими часами, фейковыми внешними
    /// системами и без фонового worker-а: тесты вызывают шаги worker-а сами.
    /// </summary>
    public ServiceProvider CreateServices(FixedTimeProvider clock, Action<PipelineOptions>? pipeline = null, FakeBorrowerGateway? gateway = null, string? database = null,
        IDictionary<string, string?>? settings = null, Action<IServiceCollection>? configure = null)
    {
        var connectionString = database is null
            ? ConnectionString
            : new Npgsql.NpgsqlConnectionStringBuilder(ConnectionString) { Database = database }.ConnectionString;
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = connectionString,
                ["Pipeline:RunWorker"] = "false",
                ["Pipeline:StepDelayMs"] = "0",
            })
            .AddInMemoryCollection(settings ?? new Dictionary<string, string?>())
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplicationLayer();
        services.AddInfrastructure(configuration);
        services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock));
        services.Replace(ServiceDescriptor.Singleton<IBorrowerDataGateway>(gateway ?? new FakeBorrowerGateway(clock)));
        if (pipeline is not null) services.PostConfigure(pipeline);
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    public static OutboxWorker CreateWorker(IServiceProvider services) => ActivatorUtilities.CreateInstance<OutboxWorker>(services);

    public async Task ResetAsync()
    {
        await using var services = CreateServices(new FixedTimeProvider());
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync(
            "TRUNCATE snapshot_archives, tranche_plan_changes, document_objects, document_contents, draft_checks, ai_actions, bank_offers, offer_preferences, offer_campaigns, loan_signals, restructurings, loan_bucket_moves, tranches, tranche_documents, loan_operations, loan_schedule_items, loans, agent_commissions, agent_mandates, notifications, outbox_messages, application_history, application_documents, loan_applications");
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
