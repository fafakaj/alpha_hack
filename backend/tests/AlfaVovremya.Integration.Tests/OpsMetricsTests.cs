using AlfaVovremya.Domain.Products;
using AlfaVovremya.Infrastructure.Observability;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>
/// /metrics на настоящем PostgreSQL: очередь outbox и её возраст, dead letter, задержанные заявки,
/// решения по исходам (из jsonb паспорта решения), заявки по статусам, предохранители источников.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class OpsMetricsTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly FixedTimeProvider _clock = new();

    public async ValueTask InitializeAsync() => await postgres.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Metrics_show_outbox_dead_letters_decisions_and_circuits_in_prometheus_format()
    {
        await using var services = postgres.CreateServices(_clock);
        var ct = TestContext.Current.CancellationToken;
        await OutboxWorkerTests.SubmitAsync(services, "coffee", ProductCode.Overdraft, 450_000, 12);
        await OutboxWorkerTests.SubmitAsync(services, "factory", ProductCode.Secured, 55_000_000, 120);
        var worker = PostgresFixture.CreateWorker(services);
        for (var i = 0; i < 10 && await worker.ProcessBatchAsync(ct) > 0; i++)
        {
        }
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = _clock.GetUtcNow();
            var any = db.Applications.Select(a => a.Id).First();
            db.Outbox.Add(new OutboxMessage { SubjectId = any, Step = "Validation", CreatedAt = now.AddSeconds(-90), AvailableAt = now });
            db.Outbox.Add(new OutboxMessage { SubjectId = any, Step = "Validation", CreatedAt = now.AddSeconds(-5), AvailableAt = now });
            db.Outbox.Add(new OutboxMessage { SubjectId = any, Step = "Enrichment", CreatedAt = now.AddMinutes(-10), AvailableAt = now, ProcessedAt = now, LastError = "Внешний источник недоступен" });
            await db.SaveChangesAsync(ct);
        }

        string text;
        await using (var scope = services.CreateAsyncScope())
            text = PrometheusText.Write(await scope.ServiceProvider.GetRequiredService<OpsMetricsCollector>().CollectAsync(ct));

        var lines = text.Split('\n');
        Assert.Contains("alfa_outbox_pending{kind=\"pipeline\"} 2", lines);
        Assert.Contains("alfa_outbox_oldest_pending_age_seconds{kind=\"pipeline\"} 90", lines);
        Assert.Contains("alfa_outbox_dead_letters{kind=\"pipeline\"} 1", lines);
        Assert.Contains("alfa_applications_stalled 0", lines);
        Assert.Contains("alfa_decisions{outcome=\"APPROVED\",decided_by=\"auto\"} 1", lines);
        Assert.Contains("alfa_decisions{outcome=\"MANUAL_REVIEW\",decided_by=\"auto\"} 1", lines);
        Assert.Contains("alfa_applications{status=\"APPROVED\"} 1", lines);
        Assert.Contains("alfa_applications{status=\"MANUAL_REVIEW\"} 1", lines);
        // Источники ещё не вызывались (в тесте внешние системы — фейк): предохранители замкнуты
        foreach (var source in new[] { "egrul", "pb", "girbo", "bki", "rko" })
            Assert.Contains($"alfa_external_circuit_state{{source=\"{source}\"}} 0", lines);
        Assert.Contains("# TYPE alfa_outbox_pending gauge", lines);
        Assert.EndsWith("\n", text);
    }
}
