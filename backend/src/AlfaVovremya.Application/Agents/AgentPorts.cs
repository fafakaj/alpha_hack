using AlfaVovremya.Domain.Agents;

namespace AlfaVovremya.Application.Agents;

/// <summary>Каталог агентов: кто такой агент с этим ID. Откуда берутся учётки — забота реализации (задача A4).</summary>
public interface IAgentDirectory
{
    Task<AgentRef?> FindAsync(string agentId, CancellationToken ct);
    Task<IReadOnlyList<AgentRef>> ListAsync(CancellationToken ct);
}

/// <summary>Доступы и вознаграждения агентов. Хранятся в той же БД, что заявки.</summary>
public interface IAgentRepository
{
    /// <summary>Удерживает действующий мандат до записи черновика. Отзыв подождёт завершения операции.</summary>
    Task<T> WithCreationLockAsync<T>(string agentId, string inn, Func<Task<T>> create, CancellationToken ct);
    /// <summary>Удерживает мандат с момента чтения списка черновиков до сохранения отзыва.</summary>
    Task<T> WithRevocationLockAsync<T>(Guid id, string inn, Func<Task<T>> revoke, CancellationToken ct);
    Task<AgentMandate?> FindMandateAsync(Guid id, CancellationToken ct);

    /// <summary>Незакрытый доступ (Pending или Active по записи; срок мог уже выйти) — не больше одного на пару агент–клиент.</summary>
    Task<AgentMandate?> FindOpenMandateAsync(string agentId, string companyInn, CancellationToken ct);
    Task<IReadOnlyList<AgentMandate>> ListMandatesByCompanyAsync(string companyInn, CancellationToken ct);
    Task<IReadOnlyList<AgentMandate>> ListMandatesByAgentAsync(string agentId, CancellationToken ct);
    void AddMandate(AgentMandate mandate);
    /// <param name="agentId">null — вознаграждения всех агентов (метрики банка).</param>
    Task<IReadOnlyList<AgentCommission>> ListCommissionsAsync(string? agentId, CancellationToken ct);

    /// <summary>Сохраняет всё изменённое в этом запросе, включая заявки: контекст общий.</summary>
    Task SaveChangesAsync(CancellationToken ct);
}

/// <summary>Агентские договоры банка: один на агента, хранятся рядом с доступами и вознаграждениями.</summary>
public interface IAgentAgreementRepository
{
    Task<AgentAgreement?> FindAsync(string agentId, CancellationToken ct);
    Task<IReadOnlyList<AgentAgreement>> ListAsync(CancellationToken ct);
    void Add(AgentAgreement agreement);
    Task SaveChangesAsync(CancellationToken ct);
}
