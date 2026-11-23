using System.Security.Claims;
using AlfaVovremya.Domain.Agents;

namespace AlfaVovremya.Api;

/// <summary>
/// ЗАГЛУШКА задачи A4 (вход агента). Роль и политика уже есть, выдачи токена ещё нет: получить роль agent сейчас нельзя,
/// поэтому методы /agent закрыты для всех — без токена 401, токен клиента или сотрудника банка 403.
///
/// Что доделать: проверку учётки в /agent/login и Results.SignIn с клеймами NameIdentifier = agent.Id и Role = agent
/// (образец — BackofficeAuth), свою реализацию IAgentDirectory вместо StubAgentDirectory. Право на конкретного клиента
/// проверять по токену не нужно: его на каждый запрос проверяет AgentMandateService.EnsureAsync (внутри AgentDraftService).
/// </summary>
public static class AgentAuth
{
    public const string Policy = "SalesAgent";
    public const string Role = "agent";

    public static void AddAgentAuth(this IServiceCollection services) =>
        services.AddAuthorizationBuilder().AddPolicy(Policy, p => p.RequireAuthenticatedUser().RequireRole(Role));

    /// <summary>ID агента — только из токена, не из запроса.</summary>
    public static string AgentId(ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new InvalidOperationException("В токене агента нет идентификатора");
}
