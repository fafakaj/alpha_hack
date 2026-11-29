using AlfaVovremya.Application;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Notifications;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Infrastructure.Persistence;

public sealed class EfAgentRepository(AppDbContext db) : IAgentRepository
{
    public Task<T> WithCreationLockAsync<T>(string agentId, string inn, Func<Task<T>> create, CancellationToken ct) =>
        WithMandateLockAsync(
            $"""SELECT "Id" AS "Value" FROM agent_mandates WHERE "AgentId" = {agentId} AND "CompanyInn" = {inn} AND "Status" = 'Active' FOR SHARE""",
            $"Клиент с ИНН {inn} не найден среди ваших клиентов", create, ct);

    public Task<T> WithRevocationLockAsync<T>(Guid id, string inn, Func<Task<T>> revoke, CancellationToken ct) =>
        WithMandateLockAsync(
            $"""SELECT "Id" AS "Value" FROM agent_mandates WHERE "Id" = {id} AND "CompanyInn" = {inn} FOR UPDATE""",
            $"Доступ {id} не найден", revoke, ct);

    private async Task<T> WithMandateLockAsync<T>(FormattableString query, string missing, Func<Task<T>> change, CancellationToken ct)
    {
        async Task<T> LockedAsync()
        {
            // Получаем сами строки. Если разрешение появится во время запроса, используем его со следующего запроса.
            if (db.Database.IsSqlite())
                query = System.Runtime.CompilerServices.FormattableStringFactory.Create(
                    query.Format.Replace(" FOR SHARE", "").Replace(" FOR UPDATE", ""), query.GetArguments());
            var ids = await db.Database.SqlQuery<Guid>(query).ToListAsync(ct);
            if (ids.Count == 0) throw new NotFoundException(missing);
            foreach (var entry in db.ChangeTracker.Entries<AgentMandate>().Where(e => e.State == EntityState.Unchanged && ids.Contains(e.Entity.Id)).ToList())
                await entry.ReloadAsync(ct);
            return await change();
        }

        // Подтверждение ИИ уже держит транзакцию записи журнала и черновика.
        if (db.Database.CurrentTransaction is not null) return await LockedAsync();
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var result = await LockedAsync();
            await transaction.CommitAsync(token);
            return result;
        }, ct);
    }

    public Task<AgentMandate?> FindMandateAsync(Guid id, CancellationToken ct) => db.AgentMandates.FirstOrDefaultAsync(m => m.Id == id, ct);

    public Task<AgentMandate?> FindOpenMandateAsync(string agentId, string companyInn, CancellationToken ct) =>
        db.AgentMandates.FirstOrDefaultAsync(m => m.AgentId == agentId && m.CompanyInn == companyInn
            && (m.Status == MandateStatus.Pending || m.Status == MandateStatus.Active), ct);

    public async Task<IReadOnlyList<AgentMandate>> ListMandatesByCompanyAsync(string companyInn, CancellationToken ct) =>
        await db.AgentMandates.Where(m => m.CompanyInn == companyInn).OrderByDescending(m => m.RequestedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<AgentMandate>> ListMandatesByAgentAsync(string agentId, CancellationToken ct) =>
        await db.AgentMandates.Where(m => m.AgentId == agentId).OrderByDescending(m => m.RequestedAt).ToListAsync(ct);

    public void AddMandate(AgentMandate mandate) => db.AgentMandates.Add(mandate);

    public async Task<IReadOnlyList<AgentCommission>> ListCommissionsAsync(string? agentId, CancellationToken ct)
    {
        // Старые стенды хранят начисление за открытие лимита. Для всех овердрафтов источником служат выборки из журнала.
        var result = await db.AgentCommissions.AsNoTracking()
            .Where(c => (agentId == null || c.AgentId == agentId) &&
                !db.Applications.Any(a => a.Id == c.ApplicationId && a.Product == ProductCode.Overdraft))
            .ToListAsync(ct);
        var draws = await db.Loans.Where(l => l.Product == ProductCode.Overdraft && l.AgentId != null &&
                (agentId == null || l.AgentId == agentId))
            .SelectMany(l => l.Operations.Where(o => o.Kind == LoanOperationKind.Draw),
                (l, o) => new { l.ApplicationId, Agent = l.AgentId!, o.Id, o.No, o.Amount, o.At })
            .OrderBy(o => o.ApplicationId).ThenBy(o => o.No).ToListAsync(ct);
        foreach (var application in draws.GroupBy(d => d.ApplicationId))
        {
            decimal drawnBefore = 0;
            var drawNo = 0;
            foreach (var draw in application)
            {
                result.Add(AgentCommission.ForDraw(draw.ApplicationId, draw.Agent, draw.Id, ++drawNo, drawnBefore, draw.Amount, draw.At));
                drawnBefore += draw.Amount;
            }
        }
        return result.OrderByDescending(c => c.AccruedAt).ThenByDescending(c => c.Id).ToList();
    }

    public async Task SaveChangesAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Два одновременных запроса доступа к одному клиенту: индекс пропустил только первый
            throw new DuplicateRequestException(ex);
        }
    }
}

public sealed class EfAgentAgreementRepository(AppDbContext db) : IAgentAgreementRepository
{
    public Task<AgentAgreement?> FindAsync(string agentId, CancellationToken ct) => db.AgentAgreements.FirstOrDefaultAsync(a => a.AgentId == agentId, ct);

    public async Task<IReadOnlyList<AgentAgreement>> ListAsync(CancellationToken ct) =>
        await db.AgentAgreements.AsNoTracking().OrderBy(a => a.SignedOn).ToListAsync(ct);

    public void Add(AgentAgreement agreement) => db.AgentAgreements.Add(agreement);

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}

public sealed class EfNotificationRepository(AppDbContext db, TimeProvider clock) : INotificationRepository
{
    public async Task<IReadOnlyList<Notification>> ListAsync(Recipient recipient, bool unreadOnly, int limit, CancellationToken ct) =>
        await For(recipient).AsNoTracking().Where(n => !unreadOnly || n.ReadAt == null).OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).Take(limit).ToListAsync(ct);

    public Task<int> CountUnreadAsync(Recipient recipient, CancellationToken ct) => For(recipient).CountAsync(n => n.ReadAt == null, ct);

    public async Task<bool> MarkReadAsync(Recipient recipient, Guid id, DateTimeOffset now, CancellationToken ct) =>
        await For(recipient).Where(n => n.Id == id).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, n => n.ReadAt ?? now), ct) == 1;

    public Task MarkAllReadAsync(Recipient recipient, DateTimeOffset now, CancellationToken ct) =>
        For(recipient).Where(n => n.ReadAt == null).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), ct);

    private IQueryable<Notification> For(Recipient recipient)
    {
        var mine = db.Notifications.Where(n => n.Role == recipient.Role && n.RecipientId == recipient.Id);
        if (recipient.Role != RecipientRole.Agent) return mine;

        // Сообщение о самом доступе остаётся у адресата. Сведения по заявке доступны при тех же правах, что и карточка.
        var now = clock.GetUtcNow();
        return mine.Where(n => n.ApplicationId == null || db.Applications.Any(a =>
            a.Id == n.ApplicationId && a.AgentId == recipient.Id &&
            db.AgentMandates.Any(m => m.AgentId == recipient.Id && m.CompanyInn == a.CompanyInn &&
                m.Status == MandateStatus.Active && m.ValidUntil > now &&
                (m.Rights & MandateRights.ViewApplications) == MandateRights.ViewApplications)));
    }
}
