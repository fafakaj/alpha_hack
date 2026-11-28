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

    /// <summary>
    /// Агентские договоры агентов-заглушек: агенты есть в любом режиме, значит, и договоры с ними. Оба — ИП на УСН «Доходы».
    /// Реквизиты условные. Настоящий каталог (A4) будет вести договоры сам.
    /// </summary>
    public static readonly IReadOnlyList<(AgentRef Agent, string Number, DateOnly SignedOn, string LegalName, string Inn, string Ogrnip)> Agreements =
    [
        (Sokolova, "АД-2026/014", new DateOnly(2026, 9, 1), "ИП Соколова Ирина Андреевна", "772800000014", "326774600000014"),
        (Demin, "АД-2026/027", new DateOnly(2026, 10, 15), "ИП Дёмин Павел Сергеевич", "631500000027", "326631600000027"),
    ];

    public Task<AgentRef?> FindAsync(string agentId, CancellationToken ct) => Task.FromResult(All.FirstOrDefault(a => a.Id == agentId));

    public Task<IReadOnlyList<AgentRef>> ListAsync(CancellationToken ct) => Task.FromResult(All);
}
