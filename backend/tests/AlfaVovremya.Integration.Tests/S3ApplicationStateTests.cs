using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using AlfaVovremya.TestKit;
using Amazon.S3;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

public abstract class S3StorageTest : IAsyncLifetime
{
    private const string Config = """{"identities":[{"name":"test","credentials":[{"accessKey":"test","secretKey":"test-secret"}],"actions":["Admin","Read","Write","List"]}]}""";
    private readonly LocalSeaweed? _local = LocalSeaweed.FromEnvironment();
    private IContainer? _container;
    private string Url => _local?.Url ?? $"http://{_container!.Hostname}:{_container.GetMappedPublicPort(8333)}";
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected Dictionary<string, string?> Settings => new()
    {
        ["Storage:Provider"] = "s3", ["Documents:AccessKey"] = "test", ["Documents:SecretKey"] = "test-secret",
        ["Documents:ServiceUrl"] = Url, ["Pipeline:StepDelayMs"] = "0",
    };

    protected ApiFactory Replica(string bucket = "documents")
    {
        var settings = Settings;
        settings["Documents:Bucket"] = bucket;
        return new("Host=127.0.0.1;Port=1;Timeout=1", settings);
    }

    public async ValueTask InitializeAsync()
    {
        if (_local is not null) await _local.StartAsync(Config, Ct);
        else
        {
            _container = new ContainerBuilder("chrislusf/seaweedfs:4.55")
                .WithCommand("server", "-dir=/data", "-s3", "-s3.config=/etc/s3.json")
                .WithResourceMapping(Encoding.UTF8.GetBytes(Config), "/etc/s3.json").WithPortBinding(8333, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Start Seaweed S3 API Server")).Build();
            await _container.StartAsync(Ct);
        }
        using var client = new AmazonS3Client("test", "test-secret", new AmazonS3Config { ServiceURL = Url, ForcePathStyle = true });
        await client.PutBucketAsync("documents", Ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null) await _container.DisposeAsync();
        if (_local is not null) await _local.DisposeAsync();
    }

}

public sealed class S3ApplicationStateTests : S3StorageTest
{
    [Fact]
    public async Task Migrator_seeds_agent_drafts_across_worker_commits_and_can_run_again()
    {
        await using var api = Replica();
        using var client = api.CreateClient();
        for (var run = 0; run < 2; run++)
        {
            await using var scope = api.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AlfaVovremya.Api.DemoData>().SeedAsync(Ct);
        }
        await using var check = api.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.Applications.CountAsync(a => a.IdempotencyKey == "agent-1:demo-coffee", Ct));
    }

    [Fact]
    public async Task Replicas_replay_concurrent_submission_with_the_same_key()
    {
        var inn = SeedPersonas.Get("coffee").Inn;
        var url = $"/api/v1/companies/{inn}/applications";
        await using var first = Replica();
        await using var second = Replica();
        using var client = await first.CreateClientForAsync(inn);
        using var other = second.CreateClient();
        other.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        foreach (var sender in new[] { client, other }) sender.DefaultRequestHeaders.Add("Idempotency-Key", "same-submission");
        var form = new { product = "EXPRESS", amount = 800_000, termMonths = 24, purpose = "Оборотные средства",
            collateral = false, umbrella = false, consents = new { creditBureau = true, personalData = true, taxData = true }, source = "MANUAL" };
        var responses = await Task.WhenAll(client.PostAsJsonAsync(url, form, Ct), other.PostAsJsonAsync(url, form, Ct));
        using var a = responses[0];
        using var b = responses[1];
        Assert.Equal(new[] { 200, 201 }, responses.Select(r => (int)r.StatusCode).Order());
        var id = (await a.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        Assert.Equal(id, (await b.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid());
        using var changed = await other.PostAsJsonAsync(url, form with { amount = 900_000 }, Ct);
        Assert.Equal(System.Net.HttpStatusCode.UnprocessableEntity, changed.StatusCode);
        await using var scope = second.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.Applications.CountAsync(x => x.IdempotencyKey == "same-submission", Ct));
        Assert.Equal(1, await db.Outbox.CountAsync(x => x.SubjectId == id &&
            x.Kind == AlfaVovremya.Application.Pipeline.OutboxKind.Pipeline, Ct));
    }

    [Fact]
    public async Task Two_workers_disburse_once_and_new_API_reads_the_loan_and_existing_session_from_S3()
    {
        var inn = SeedPersonas.Get("coffee").Inn;
        var applications = $"/api/v1/companies/{inn}/applications";
        Guid id;
        string token;
        await using (var api = Replica())
        {
            using var client = await api.CreateClientForAsync(inn);
            token = client.DefaultRequestHeaders.Authorization!.Parameter!;
            using var submit = await client.PostAsJsonAsync(applications, new
            {
                product = "EXPRESS", amount = 800_000, termMonths = 24, purpose = "Оборотные средства",
                collateral = false, umbrella = false, consents = new { creditBureau = true, personalData = true, taxData = true }, source = "MANUAL",
            }, Ct);
            submit.EnsureSuccessStatusCode();
            id = (await submit.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        }

        await using var first = Replica();
        await using var second = Replica();
        using var restoredClient = first.CreateClient();
        restoredClient.DefaultRequestHeaders.Authorization = new("Bearer", token);
        var workers = new[] { first, second }.Select(api => ActivatorUtilities.CreateInstance<OutboxWorker>(api.Services)).ToArray();
        async Task DrainAsync()
        {
            for (var i = 0; i < 16; i++)
                if ((await Task.WhenAll(workers.Select(w => w.ProcessBatchAsync(Ct)))).Sum() == 0) return;
            throw new InvalidOperationException("Очередь заявки не опустела");
        }
        await DrainAsync();
        var url = $"{applications}/{id}";
        foreach (var action in new[] { "offer/accept", "sign" })
        {
            using var result = await restoredClient.PostAsync($"{url}/{action}", null, Ct);
            result.EnsureSuccessStatusCode();
        }
        await DrainAsync();
        await using var restarted = Replica();
        using var reader = restarted.CreateClient();
        reader.DefaultRequestHeaders.Authorization = new("Bearer", token);
        var application = await reader.GetFromJsonAsync<JsonElement>(url, Ct);
        Assert.Equal("DISBURSED", application.GetProperty("status").GetString());
        var metrics = await reader.GetStringAsync("/metrics", Ct);
        Assert.Contains("alfa_table_bytes{table=", metrics);
        Assert.Matches(@"(?m)^alfa_database_bytes [1-9][0-9]*$", metrics);
        await using var scope = restarted.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.Loans.CountAsync(l => l.ApplicationId == id, Ct));
        Assert.Equal(0, await db.Outbox.CountAsync(m => m.SubjectId == id && m.ProcessedAt == null && m.Kind == AlfaVovremya.Application.Pipeline.OutboxKind.Pipeline, Ct));
    }
}
