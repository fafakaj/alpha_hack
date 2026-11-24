using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Lending;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace AlfaVovremya.Infrastructure.Persistence;

/// <summary>
/// Кредиты для заявок, выданных до появления таблиц (J3-R2): дата — из журнала заявки, график — по оферте.
/// Кодом, а не SQL в миграции: график считает тот же домен, что и для новых кредитов. Запускать можно сколько угодно раз.
/// </summary>
public sealed class LoanBackfill(AppDbContext db, ILogger<LoanBackfill> logger)
{
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var missing = await db.Applications.AsNoTracking()
            .Where(a => a.Status == ApplicationStatus.Disbursed && !db.Loans.Any(l => l.ApplicationId == a.Id))
            .OrderBy(a => a.Number)
            .ToListAsync(ct);
        var created = 0;
        foreach (var application in missing)
        {
            var disbursed = application.History.LastOrDefault(e => e.To == ApplicationStatus.Disbursed);
            if (Loan.For(application, disbursed?.At ?? application.UpdatedAt) is not { } loan)
            {
                logger.LogWarning("Заявка A-{Number} выдана без оферты в паспорте решения — кредит не создан", application.Number);
                continue;
            }
            db.Loans.Add(loan);
            try
            {
                await db.SaveChangesAsync(ct);
                created++;
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // Тот же перенос в это же время сделал другой экземпляр
            }
            db.ChangeTracker.Clear();
        }
        if (created > 0) logger.LogInformation("Создано кредитов для выданных ранее заявок: {Count}", created);
        return created;
    }
}
