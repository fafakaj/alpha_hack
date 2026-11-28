using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Infrastructure.Pipeline;

/// <summary>Догоняет банковскую дату после простоя. Worker начисляет проценты и пени за каждый пропущенный день.</summary>
public sealed class LoanCalendar(IServiceScopeFactory scopes, TimeProvider clock, ILogger<LoanCalendar> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10), clock);
        do
        {
            try { await RunAsync(stoppingToken); }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested) { logger.LogWarning(e, "Не удалось запланировать банковский день"); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<int> RunAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var today = BankDay.Of(clock.GetUtcNow());
        var step = FormattableString.Invariant($"{today:yyyy-MM-dd}:CALENDAR");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Общая блокировка планировщиков действует до фиксации заданий в очереди.
        if (db.Database.IsNpgsql()) await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(187360321)", ct);
        var now = await db.StorageTimeAsync(ct);
        object storedTime = db.Database.IsSqlite() ? now.UtcTicks : now;
        var queued = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO outbox_messages ("Kind", "SubjectId", "Step", "CreatedAt", "AvailableAt", "Attempts")
            SELECT 'LoanDay', l."Id", {step}, {storedTime}, {storedTime}, 0 FROM loans l
            WHERE l."Status" <> 'Closed' AND l."BusinessDate" < {today}
              AND NOT EXISTS (SELECT 1 FROM outbox_messages m WHERE m."Kind" = 'LoanDay'
                AND m."SubjectId" = l."Id" AND (m."ProcessedAt" IS NULL OR m."Step" = {step}))
            """, ct);
        await tx.CommitAsync(ct);
        return queued;
    }
}
