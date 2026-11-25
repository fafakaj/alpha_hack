using AlfaVovremya.Application.Feed;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Infrastructure.Documents;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Pipeline;

/// <summary>Сроки хранения (J10-R8). Report — только показать, что удалилось бы; Delete — удалять. Сроки — ДОПУЩЕНИЯ прототипа.</summary>
public sealed class RetentionOptions
{
    public const string Section = "Retention";
    public bool Delete { get; set; }
    public int NotificationDays { get; set; } = 180;
    public int FeedEventDays { get; set; } = 365;
    public int DraftCheckDays { get; set; } = 90;
    public int AiActionDays { get; set; } = 365;
    public int ClosedSnapshotDays { get; set; } = 365;
    public int ClosedOfferDays { get; set; } = 365;
}

public sealed record RetentionLine(string Data, int Days, int Rows, string Action);

public sealed class DataRetentionJob(IServiceScopeFactory scopes, IOptions<RetentionOptions> options, IOptions<DocumentStoreOptions> documents, ILogger<DataRetentionJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                foreach (var line in await RunAsync(stoppingToken)) logger.LogInformation("Хранение: {Data} старше {Days} дн. — {Rows} строк, {Action}", line.Data, line.Days, line.Rows, line.Action);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Проверка сроков хранения не удалась");
            }
        }
    }

    internal async Task<IReadOnlyList<RetentionLine>> RunAsync(CancellationToken ct)
    {
        var o = options.Value;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTimeOffset.UtcNow;
        var lines = new List<RetentionLine>();
        async Task Do<T>(string name, int days, IQueryable<T> old) where T : class
        {
            var rows = o.Delete ? await old.ExecuteDeleteAsync(ct) : await old.CountAsync(ct);
            lines.Add(new(name, days, rows, o.Delete ? "удалено" : "удалилось бы (режим отчёта)"));
        }
        await Do("уведомления", o.NotificationDays, db.Notifications.Where(n => n.CreatedAt < now.AddDays(-o.NotificationDays)));
        await Do("события ленты", o.FeedEventDays, db.Set<FeedEvent>().Where(e => e.At < now.AddDays(-o.FeedEventDays)));
        await Do("проверки черновиков", o.DraftCheckDays, db.DraftChecks.Where(c => c.StartedAt < now.AddDays(-o.DraftCheckDays)));
        await Do("действия ИИ", o.AiActionDays, db.AiActions.Where(a => a.At < now.AddDays(-o.AiActionDays)));
        await Do("закрытые предложения", o.ClosedOfferDays, db.BankOffers.Where(b => b.ClosedAt < now.AddDays(-o.ClosedOfferDays)));
        if (documents.Value.UseS3)
        {
            var archive = scope.ServiceProvider.GetRequiredService<SnapshotArchive>();
            var count = await archive.RunAsync(now.AddDays(-o.ClosedSnapshotDays), o.Delete, ct);
            lines.Add(new("снимки закрытых заявок", o.ClosedSnapshotDays, count,
                o.Delete ? "перенесено в архив S3" : "перенеслось бы в архив S3 (режим отчёта)"));
        }
        if (documents.Value.UseS3 && !await db.Outbox.AnyAsync(m => m.Kind == OutboxKind.DocumentSweep && m.ProcessedAt == null, ct))
        {
            db.Outbox.Add(new OutboxMessage { Kind = OutboxKind.DocumentSweep, SubjectId = Guid.CreateVersion7(), CreatedAt = now, AvailableAt = now });
            await db.SaveChangesAsync(ct);
        }
        return lines;
    }
}
