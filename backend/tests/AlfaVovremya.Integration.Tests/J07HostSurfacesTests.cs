using System.Net;
using AlfaVovremya.Api;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Application.Feed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>J7: один образ — разные процессы; базу готовит отдельный запуск --migrate.</summary>
[Collection(PostgresCollection.Name)]
public sealed class J07HostSurfacesTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("api", "/api/v1/products", HttpStatusCode.OK)]
    [InlineData("api", "/health/ready", HttpStatusCode.OK)]
    [InlineData("worker", "/api/v1/products", HttpStatusCode.NotFound)]
    [InlineData("worker", "/api/v1/backoffice/applications", HttpStatusCode.NotFound)]
    [InlineData("worker", "/openapi/v1.json", HttpStatusCode.NotFound)]
    [InlineData("worker", "/health/live", HttpStatusCode.OK)]
    [InlineData("worker", "/metrics", HttpStatusCode.OK)]
    [InlineData("client", "/api/v1/products", HttpStatusCode.OK)]
    [InlineData("client", "/api/v1/agent/me", HttpStatusCode.NotFound)]
    [InlineData("agent", "/api/v1/agent/me", HttpStatusCode.Unauthorized)]
    [InlineData("agent", "/api/v1/backoffice/products", HttpStatusCode.NotFound)]
    [InlineData("bank", "/api/v1/backoffice/products", HttpStatusCode.Unauthorized)]
    [InlineData("bank", "/api/v1/products", HttpStatusCode.NotFound)]
    [InlineData("jobs", "/api/v1/products", HttpStatusCode.NotFound)]
    [InlineData("api,worker", "/api/v1/products", HttpStatusCode.OK)]
    // verifies: J7-R1
    public async Task Process_serves_only_its_surface(string surfaces, string path, HttpStatusCode expected)
    {
        await using var app = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres), new Dictionary<string, string?> { ["Host:Surfaces"] = surfaces });
        var response = await app.CreateClient().GetAsync(path, Ct);
        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData(null, true, true)]
    [InlineData("", true, true)]
    [InlineData("api", true, false)]
    [InlineData("worker", false, true)]
    [InlineData(" api , worker ", true, true)]
    public void Surfaces_are_read_from_config(string? value, bool api, bool worker) =>
        Assert.Equal((api, worker), (HostSurfaces.From(Config(value)).Api, HostSurfaces.From(Config(value)).Worker));

    [Fact]
    public void Typo_in_surfaces_stops_the_start() =>
        Assert.Contains("workers", Assert.Throws<InvalidOperationException>(() => HostSurfaces.From(Config("workers"))).Message);

    [Fact]
    public async Task Migration_run_prepares_empty_database_and_may_be_repeated()
    {
        var connection = await ApiFactory.CreateDatabaseAsync(postgres);
        await using var app = new ApiFactory(connection, new Dictionary<string, string?> { ["Database:MigrateOnStartup"] = "false" });
        _ = app.CreateClient();

        // Сам процесс базу не трогает: иначе экземпляры готовили бы её наперегонки
        Assert.NotEmpty(await Db(app, db => db.Database.GetPendingMigrationsAsync(Ct)));

        Assert.Equal(0, await Migration.RunAsync(app.Services, Ct));
        Assert.Empty(await Db(app, db => db.Database.GetPendingMigrationsAsync(Ct)));
        var cards = await Db(app, db => db.Set<FeedCard>().CountAsync(Ct));
        Assert.True(cards > 0);

        Assert.Equal(0, await Migration.RunAsync(app.Services, Ct));
        Assert.Equal(cards, await Db(app, db => db.Set<FeedCard>().CountAsync(Ct)));
    }

    private static async Task<T> Db<T>(ApiFactory app, Func<AppDbContext, Task<T>> read)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static IConfiguration Config(string? surfaces) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Host:Surfaces"] = surfaces }).Build();
}
