using System.Data;
using AlfaVovremya.Application.Lending;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AlfaVovremya.Infrastructure.Persistence;

public sealed class EfLoanRepository(AppDbContext db) : ILoanRepository
{
    /// <summary>График и операции — отдельными запросами: их произведение за годы просрочки — сотни тысяч строк.</summary>
    private IQueryable<Loan> Loans => db.Loans.AsSplitQuery();

    public Task<Loan?> FindAsync(Guid id, CancellationToken ct) => SnapshotAsync(() => Loans.FirstOrDefaultAsync(l => l.Id == id, ct), ct);

    public async Task<IReadOnlyList<Loan>> ListByCompanyAsync(string companyInn, CancellationToken ct) =>
        await SnapshotAsync(() => Loans.Where(l => l.CompanyInn == companyInn).OrderByDescending(l => l.Number).ToListAsync(ct), ct);

    /// <summary>Отдельные запросы видят один и тот же момент: иначе остаток был бы до чужого платежа, а операции — уже после.</summary>
    private async Task<T> SnapshotAsync<T>(Func<Task<T>> read, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null) return await read();
        await using var tx = await db.Database.BeginTransactionAsync(db.Database.IsSqlite() ? IsolationLevel.Serializable : IsolationLevel.RepeatableRead, ct);
        var result = await read();
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<IReadOnlyList<LoanRow>> ListAsync(LoanStatus? status, DelayBucket? delay, SignalCode? signal, int limit, CancellationToken ct) =>
        await WithBucket(db.Loans)
            .Where(x => (status == null || x.Loan.Status == status) && (delay == null || x.Delay == delay)
                        && (signal == null || x.Loan.Signals.Any(s => s.ResolvedAt == null && s.Code == signal)))
            .OrderByDescending(x => x.Loan.DaysPastDue).ThenByDescending(x => x.Loan.Number)
            .Take(limit)
            .Select(x => new LoanRow(x.Loan.Id, x.Loan.Number, x.Loan.CompanyInn, x.Loan.Product, x.Loan.Status, x.Loan.OpenedOn, x.Loan.BusinessDate,
                x.Loan.ApprovedAmount, x.Loan.PrincipalOutstanding, x.Loan.PenaltyDue, x.Loan.DaysPastDue, x.Loan.Discrepancy,
                x.Loan.Signals.Where(s => s.ResolvedAt == null).Select(s => s.Code).ToList()))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<PortfolioCell>> PortfolioAsync(CancellationToken ct) =>
        await WithBucket(db.Loans)
            .GroupBy(x => new { x.Loan.Status, x.Delay })
            .Select(g => new PortfolioCell(g.Key.Status, g.Key.Delay, g.Count(), g.Sum(x => x.Loan.PrincipalOutstanding),
                g.Sum(x => x.Loan.Product == ProductCode.Overdraft ? x.Loan.ApprovedAmount : 0)))
            .ToListAsync(ct);

    private sealed class Bucketed
    {
        public required Loan Loan { get; init; }
        public required DelayBucket Delay { get; init; }
    }

    private static IQueryable<Bucketed> WithBucket(IQueryable<Loan> loans) => loans.Select(l => new Bucketed
    {
        Loan = l,
        Delay = l.DaysPastDue == 0 ? DelayBucket.None
            : l.DaysPastDue <= 30 ? DelayBucket.UpTo30
            : l.DaysPastDue <= 60 ? DelayBucket.UpTo60
            : l.DaysPastDue < LendingPolicy.DefaultAfterDays ? DelayBucket.BeforeDefault
            : DelayBucket.Default,
    });

    public async Task<IReadOnlyList<LoanRequestRow>> RequestsAsync(CancellationToken ct)
    {
        // Вложенные коллекции проецируем списком и разворачиваем в памяти: SelectMany с полями кредита требует SQL APPLY, которого нет в SQLite
        var restructurings = (await db.Loans.AsNoTracking()
                .Select(l => new { l.Id, l.Number, l.CompanyInn, Open = l.Restructurings.Where(r => r.Status == RestructuringStatus.Requested || r.Status == RestructuringStatus.AwaitingSecond)
                    .Select(r => new { r.RequestedAt, r.Reason, r.Status }).ToList() })
                .ToListAsync(ct))
            .SelectMany(l => l.Open.Select(r => new { l.Id, l.Number, l.CompanyInn, r.RequestedAt, r.Reason, r.Status })).ToList();
        var tranches = (await db.Loans.AsNoTracking()
                .Select(l => new { l.Id, l.Number, l.CompanyInn, Open = l.Tranches.Where(t => t.Status == TrancheStatus.Requested).Select(t => new { t.RequestedAt, t.No, t.Purpose }).ToList() })
                .ToListAsync(ct))
            .SelectMany(l => l.Open.Select(t => new { l.Id, l.Number, l.CompanyInn, t.RequestedAt, t.No, t.Purpose })).ToList();
        return [.. restructurings.Select(r => new LoanRequestRow(r.Id, r.Number, r.CompanyInn, r.Status == RestructuringStatus.AwaitingSecond ? "Новый график: нужна вторая подпись" : "Новый график", r.RequestedAt, r.Reason))
            .Concat(tranches.Select(t => new LoanRequestRow(t.Id, t.Number, t.CompanyInn, $"Транш {t.No}", t.RequestedAt ?? default, t.Purpose))).OrderBy(r => r.At)];
    }

    // Окно «30 дней от дня кредита» считаем в памяти: коррелированный фильтр требует SQL APPLY, которого нет в SQLite (состояние в S3)
    public async Task<IReadOnlyList<BucketMigration>> MigrationsAsync(CancellationToken ct) =>
        [.. (await db.Loans.AsNoTracking().Select(l => new { l.BusinessDate, Moves = l.BucketMoves.Select(m => new { m.On, m.From, m.To }).ToList() }).ToListAsync(ct))
            .SelectMany(l => l.Moves.Where(m => m.On > l.BusinessDate.AddDays(-30)))
            .GroupBy(m => new { m.From, m.To }).Select(g => new BucketMigration(g.Key.From, g.Key.To, g.Count()))];

    public async Task<IReadOnlyList<Guid>> OpenIdsAsync(CancellationToken ct) =>
        await db.Loans.OrderBy(l => l.Number).Select(l => l.Id).ToListAsync(ct);

    public async Task<bool> TrySaveAsync(CancellationToken ct)
    {
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Строку кредита занимаем до вставки операций. Иначе обе вставки держали бы её «на чтение» (внешний ключ)
            // и ждали друг друга при обновлении — взаимная блокировка вместо конфликта версии
            if (!db.Database.IsSqlite())
                foreach (var id in db.ChangeTracker.Entries<Loan>().Where(e => e.State == EntityState.Modified).Select(e => e.Entity.Id).Order())
                    await db.Database.ExecuteSqlAsync($"""SELECT 1 FROM loans WHERE "Id" = {id} FOR UPDATE""", ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return true;
        }
        // Кто записал первым, тот и прав: версия кредита (xmin) или номер операции уже заняты
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task QueueDaysAsync(Guid loanId, LoanDays days, CancellationToken ct)
    {
        // Время — по часам БД, как у остальных сообщений очереди
        var now = await db.StorageTimeAsync(ct);
        db.Outbox.Add(new OutboxMessage { Kind = OutboxKind.LoanDay, SubjectId = loanId, Step = days.ToString(), CreatedAt = now, AvailableAt = now });
        await db.SaveChangesAsync(ct);
    }
}
