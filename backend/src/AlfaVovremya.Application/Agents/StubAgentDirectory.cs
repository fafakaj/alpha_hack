using AlfaVovremya.Domain.Agents;

namespace AlfaVovremya.Application.Agents;

/// <summary>
/// ЗАГЛУШКА до задачи A4: два демо-агента зашиты в код. Нужны демо-данным (A10) и тестам.
/// Настоящий вход и учётки агента заменят её своей реализацией <see cref="IAgentDirectory"/> в DependencyInjection.
/// </summary>
public sealed class StubAgentDirectory : IAgentDirectory
{
    public static readonly AgentRef Sokolova = new("agent-1", "Ирина Соколова", "Брокер «Опора»");
    public static readonly AgentRef Demin = new("agent-2", "Павел Дёмин", "Финанс-Партнёр");

    private static readonly IReadOnlyList<AgentRef> All = [Sokolova, Demin];

    public Task<AgentRef?> FindAsync(string agentId, CancellationToken ct) => Task.FromResult(All.FirstOrDefault(a => a.Id == agentId));

    public Task<IReadOnlyList<AgentRef>> ListAsync(CancellationToken ct) => Task.FromResult(All);
}
