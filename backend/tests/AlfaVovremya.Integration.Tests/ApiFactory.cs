using System.Net.Http.Json;
using AlfaVovremya.Application;
using AlfaVovremya.TestKit;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace AlfaVovremya.Integration.Tests;

/// <summary>
/// Api целиком (Program.cs: middleware, авторизация, rate limit, problem+json) поверх своей базы в контейнере PostgreSQL.
/// Внешние системы — фейк, фоновый worker выключен, демо-сид не создаётся. Две фабрики на одну базу — два экземпляра API.
/// </summary>
public sealed class ApiFactory(string connectionString, IDictionary<string, string?>? settings = null) : WebApplicationFactory<Program>
{
    public FixedTimeProvider Clock { get; } = new();

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        // У каждой фабрики своя тестовая база. Возвращённые в пул подключения больше не нужны.
        using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    /// <summary>Пароль демо-компаний на тестовом стенде.</summary>
    public const string DemoPassword = "demo-pass";

    public FakeBorrowerGateway Gateway => _gateway ??= new FakeBorrowerGateway(Clock);
    private FakeBorrowerGateway? _gateway;

    /// <summary>Адрес, с которого «пришёл» запрос (TestServer его не задаёт): например, прокси в сети compose.</summary>
    public System.Net.IPAddress? RemoteIp { get; init; }

    private sealed class RemoteIpFilter(System.Net.IPAddress ip) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, call) =>
            {
                context.Connection.RemoteIpAddress = ip;
                await call(context);
            });
            next(app);
        };
    }

    /// <summary>Новая пустая база в контейнере фикстуры: миграции применит сам API при старте.</summary>
    /// <summary>Клиент кабинета компании: берёт токен сессии по ИНН и шлёт его в каждом запросе.</summary>
    public async Task<HttpClient> CreateClientForAsync(string inn)
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync($"/api/v1/companies/{inn}/session", new { password = DemoPassword }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TestContext.Current.CancellationToken)).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public static async Task<string> CreateDatabaseAsync(PostgresFixture postgres)
    {
        var name = "api_" + Guid.NewGuid().ToString("N")[..12];
        await using var connection = new NpgsqlConnection(postgres.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
        await command.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = name }.ConnectionString;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Storage:Provider", "postgres");
        builder.UseSetting("ConnectionStrings:Postgres", connectionString);
        builder.UseSetting("Pipeline:RunWorker", "false");
        builder.UseSetting("Demo:Seed", "false");
        builder.UseSetting("ClientAuth:DemoPassword", DemoPassword);
        builder.UseSetting("Demo:Enabled", "true");
        builder.UseSetting("Backoffice:Users:0:Login", "analyst");
        builder.UseSetting("Backoffice:Users:0:Password", "test-pass");
        builder.UseSetting("Backoffice:Users:0:Name", "Е. Волкова");
        builder.UseSetting("Backoffice:Users:1:Login", "marketing");
        builder.UseSetting("Backoffice:Users:1:Password", "test-pass");
        builder.UseSetting("Backoffice:Users:1:Name", "А. Королёва");
        builder.UseSetting("Backoffice:Users:1:Roles:0", "marketing");
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
            builder.UseSetting(key, value);
        builder.ConfigureServices(services =>
        {
            if (RemoteIp is { } ip)
                services.AddSingleton<IStartupFilter>(new RemoteIpFilter(ip));
            services.Replace(ServiceDescriptor.Singleton<TimeProvider>(Clock));
            services.Replace(ServiceDescriptor.Singleton<IBorrowerDataGateway>(Gateway));
        });
    }
}
