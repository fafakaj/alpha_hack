using AlfaVovremya.Application;
using AlfaVovremya.Infrastructure;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using AlfaVovremya.TestKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace AlfaVovremya.Integration.Tests;

/// <summary>
/// Настоящий PostgreSQL в контейнере (тот же образ, что в docker-compose.yml) и миграции из Infrastructure.
/// Контейнер один на все тесты коллекции, перед каждым тестом таблицы очищаются.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    // Для отдельного локального тестового кластера без Docker. Всегда создаём собственную пустую базу.
    private readonly string? _socket = Environment.GetEnvironmentVariable("ALFA_TEST_POSTGRES_SOCKET");
    private PostgreSqlContainer? _postgres;
    private string? _localDatabase;

    public string ConnectionString => _localDatabase ?? _postgres!.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_socket))
        {
            _postgres = new PostgreSqlBuilder("postgres:17.11-alpine").Build();
            await _postgres.StartAsync();
        }
        else
        {
            if (!Path.IsPathFullyQualified(_socket)) throw new ArgumentException("Укажите каталог Unix-сокета тестового PostgreSQL");
            var db = new NpgsqlConnectionStringBuilder { Host = _socket, Username = Environment.UserName, Database = "postgres" };
            await using var connection = new NpgsqlConnection(db.ConnectionString);
            await connection.OpenAsync();
            db.Database = "fixture_" + Guid.NewGuid().ToString("N");
            await using var create = new NpgsqlCommand($"CREATE DATABASE {db.Database}", connection);
            await create.ExecuteNonQueryAsync();
            _localDatabase = db.ConnectionString;
        }
        await using var services = CreateServices(new FixedTimeProvider());
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_postgres is not null) await _postgres.DisposeAsync();
        // Локальный кластер одноразовый, его жизненным циклом управляет запустивший тесты.
    }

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
                ["Storage:Provider"] = "postgres",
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
            "TRUNCATE feed_events, document_objects, document_contents, draft_checks, ai_actions, bank_offers, offer_preferences, offer_campaigns, loan_signals, restructurings, loan_bucket_moves, tranches, tranche_documents, loan_operations, loan_schedule_items, loans, agent_commissions, client_cashbacks, agent_mandates, notifications, outbox_messages, application_history, application_documents, loan_applications");
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
