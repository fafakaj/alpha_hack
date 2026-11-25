using AlfaVovremya.Application.Lending;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Infrastructure.Pipeline;

/// <summary>Ежедневная сверка (J3-R4): остатки каждого кредита равны сумме операций. Расхождение видно в портфеле и в метрике.</summary>
public sealed class LoanReconciler(IServiceScopeFactory scopes, ILogger<LoanReconciler> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every);
        do
        {
            try
            {
                var (checkedLoans, broken) = await RunAsync(stoppingToken);
                if (broken > 0) logger.LogError("Сверка кредитов: расхождений {Broken} из {Checked}", broken, checkedLoans);
                else logger.LogInformation("Сверка кредитов: {Checked} сходятся", checkedLoans);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Сверка кредитов не удалась");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Каждый кредит — в своём scope: сверка не держит в памяти весь портфель и не мешает платежам.</summary>
    internal async Task<(int Checked, int Broken)> RunAsync(CancellationToken ct)
    {
        IReadOnlyList<Guid> ids;
        await using (var scope = scopes.CreateAsyncScope())
            ids = await scope.ServiceProvider.GetRequiredService<ILoanRepository>().OpenIdsAsync(ct);
        var broken = 0;
        foreach (var id in ids)
        {
            await using var scope = scopes.CreateAsyncScope();
            var loans = scope.ServiceProvider.GetRequiredService<ILoanRepository>();
            if (await loans.FindAsync(id, ct) is not { } loan) continue;
            // Конфликт — кредит как раз меняют: сверим его завтра
            if (loan.RecordReconciliation()) await loans.TrySaveAsync(ct);
            if (loan.Discrepancy is not null) broken++;
        }
        return (ids.Count, broken);
    }
}
