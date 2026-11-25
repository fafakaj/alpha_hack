using System.Security.Claims;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Domain.Agents;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AlfaVovremya.Api;

public sealed class ConfigAgentDirectory(IConfiguration configuration) : IAgentDirectory
{
    private sealed record Account(string Login, string Password, string Id, string Name, string Organization, bool Active = true)
    {
        public AgentRef AsAgent() => new(Id, Name, Organization);
    }

    private Account[] Accounts => configuration.GetSection("Agents:Users").Get<Account[]>() ?? [];

    public AgentRef? Authenticate(BackofficeAuth.LoginRequest request) =>
        Accounts.FirstOrDefault(a => a.Active && BackofficeAuth.SameText(a.Login, request.Login)
                                              && BackofficeAuth.SameText(a.Password, request.Password))?.AsAgent();

    public Task<AgentRef?> FindAsync(string agentId, CancellationToken ct) =>
        Task.FromResult(Accounts.FirstOrDefault(a => a.Active && a.Id == agentId)?.AsAgent());

    public Task<IReadOnlyList<AgentRef>> ListAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<AgentRef>>(Accounts.Where(a => a.Active).Select(a => a.AsAgent()).ToArray());
}

public static class AgentAuth
{
    public const string Policy = "SalesAgent";
    public const string Role = "agent";

    public static void AddAgentAuth(this IServiceCollection services)
    {
        services.AddSingleton<ConfigAgentDirectory>();
        services.RemoveAll<IAgentDirectory>();
        services.AddSingleton<IAgentDirectory>(provider => provider.GetRequiredService<ConfigAgentDirectory>());
        services.AddAuthorizationBuilder().AddPolicy(Policy, policy => policy.RequireAuthenticatedUser().RequireRole(Role));
    }

    public static IResult Login(BackofficeAuth.LoginRequest request, ConfigAgentDirectory directory)
    {
        var agent = directory.Authenticate(request);
        if (agent is null) return Results.Problem("Неверный логин или пароль", statusCode: 401);
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, agent.Id), new Claim(ClaimTypes.Name, agent.Name), new Claim(ClaimTypes.Role, Role)],
            BearerTokenDefaults.AuthenticationScheme);
        return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: BearerTokenDefaults.AuthenticationScheme);
    }

    public static string AgentId(ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new InvalidOperationException("В токене агента нет идентификатора");

    public static AgentRef Current(HttpContext context) => (AgentRef)context.Items[typeof(AgentRef)]!;

    public static async ValueTask<object?> RequireActive(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        var directory = http.RequestServices.GetRequiredService<IAgentDirectory>();
        var agent = await directory.FindAsync(AgentId(http.User), http.RequestAborted);
        if (agent is null) return Results.Problem("Доступ агента отключён", statusCode: 401);
        http.Items[typeof(AgentRef)] = agent;
        return await next(invocation);
    }
}
