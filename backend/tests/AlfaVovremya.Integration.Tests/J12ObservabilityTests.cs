using System.Diagnostics;
using System.Text.RegularExpressions;
using AlfaVovremya.Api;
using AlfaVovremya.Infrastructure.Observability;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Domain.Products;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>J12: одна трасса через очередь, маскирование в логах, метрики описаны и без персональных данных.</summary>
[Collection(PostgresCollection.Name)]
public sealed class J12ObservabilityTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Компания с ИНН 165552601875 не найдена", "Компания с ИНН 16***75 не найдена")]
    [InlineData("ИНН 5260913900, счёт 40702810900000012345", "ИНН 52***00, счёт 40***45")]
    [InlineData("GET /companies/7704301663/loans", "GET /companies/77***63/loans")]
    [InlineData("Authorization: Bearer CfDJ8abc-_.123==", "Authorization: Bearer ***")]
    [InlineData("сумма 1200000, дата 2026-11-25, порт 5432", "сумма 1200000, дата 2026-11-25, порт 5432")]
    [InlineData("заявка 0192f0c1-7c3a-7bbb-8000-165552601875", "заявка 0192f0c1-7c3a-7bbb-8000-165552601875")]
    public void J12_R3_logs_mask_personal_data_and_keep_the_rest(string text, string expected) => Assert.Equal(expected, MaskedJsonFormatter.Mask(text));

    [Fact]
    public async Task J12_R2_worker_step_continues_the_trace_of_the_request()
    {
        using var listener = new ActivityListener { ShouldListenTo = s => s.Name is Tracing.SourceName or "test", Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded };
        ActivitySource.AddActivityListener(listener);
        using var source = new ActivitySource("test");
        await postgres.ResetAsync();
        var steps = new List<Activity>();
        listener.ActivityStopped = a => { if (a.Source.Name == Tracing.SourceName) lock (steps) steps.Add(a); };
        await using var services = postgres.CreateServices(new());
        ActivityTraceId trace;
        using (var request = source.StartActivity("POST /applications")!)
        {
            trace = request.TraceId;
            await OutboxWorkerTests.SubmitAsync(services, "coffee", ProductCode.Express, 800_000, 24);
        }
        await using (var scope = services.CreateAsyncScope())
            Assert.Contains(trace.ToString(), (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Outbox.SingleAsync(Ct)).TraceParent, StringComparison.Ordinal);
        for (var i = 0; i < 5 && await PostgresFixture.CreateWorker(services).ProcessBatchAsync(Ct) > 0; i++) { }
        // И следующие шаги конвейера — та же трасса: сообщение пишет шаг, который её продолжает
        var mine = steps.Where(a => a.TraceId == trace).ToList();
        Assert.True(mine.Count >= 4, $"шагов в трассе: {mine.Count}");
    }

    [Fact]
    public async Task J12_R4_R8_every_metric_is_documented_and_has_no_personal_labels()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        var text = await api.CreateClient().GetStringAsync("/metrics", Ct);
        var names = Regex.Matches(text, "^# TYPE (\\w+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        Assert.True(names.Count > 15);
        var doc = await File.ReadAllTextAsync(Path.Combine(Root(), "docs", "observability.md"), Ct);
        Assert.All(names, n => Assert.Contains($"`{n}`", doc, StringComparison.Ordinal));
        var described = Regex.Matches(doc, "`(alfa_\\w+)`").Select(m => m.Groups[1].Value).Distinct();
        Assert.All(described, d => Assert.Contains(d, names)); // и в документе нет выдуманных
        Assert.DoesNotMatch("(inn|company|application|name)=\"", text);
        Assert.DoesNotMatch("\"\\d{10,12}\"", text);
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml"))) dir = dir.Parent;
        return dir!.FullName;
    }
}
