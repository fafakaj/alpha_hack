using AlfaVovremya.Application;
using AlfaVovremya.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Api;

public sealed class CollectionReminders(IServiceScopeFactory scopes, TimeProvider clock, ILogger<CollectionReminders> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await TickAsync(stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Не удалось обработать напоминания У-01 ({Type})", ex.GetType().Name);
            }
        }
    }

    public async Task TickAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<CollectionStore>();
        if (!store.AutoQuestions) return;
        var rows = await store.Due(clock.GetUtcNow()).OrderBy(r => r.ReminderAt)
            .Select(r => new { r.CompanyInn, r.DossierId, r.Revision, r.Snapshot }).Take(50).ToListAsync(ct);
        foreach (var row in rows)
        {
            try
            {
                await CollectionStore.WriteAsync(scopes, sp =>
                {
                    var fresh = sp.GetRequiredService<CollectionStore>();
                    return fresh.ChangeAsync(new(row.CompanyInn, IsSystem: true), row.DossierId,
                        System.Text.Json.JsonSerializer.Deserialize<AlfaVovremya.Application.Collection.CollectionDossier>(row.Snapshot)!.Version,
                        $"{row.DossierId:N}/{row.Revision}", "remind", row.Revision, d =>
                        {
                            var now = clock.GetUtcNow();
                            if (!fresh.AutoQuestions || d.ReminderDelivered || d.Status != "collecting" ||
                                d.PromiseContractOn is not { } due || CollectionCommands.MoscowDay(now) <= due ||
                                d.Files.Any(f => f.Active && f.ForRole("contract")?.Document.Status == "complete")) throw CollectionStore.Stale();
                            d.Deliver("Вы обещали договор поставки. Прикрепите его, когда он будет готов.", now, isReminder: true);
                            d.ReminderDelivered = true;
                            d.Changes.Add("Доставлено напоминание о договоре");
                            return Task.CompletedTask;
                        }, ct);
                }, ct);
            }
            catch (Exception ex) when (ex is StaleVersionException or NotFoundException or DomainException)
            {
                // A response, rights change or switch won the race. Re-read due work on the next tick.
            }
        }
    }
}
