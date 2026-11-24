using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Application.Ai;

/// <summary>Выполняет инструмент по имени. Отдельный порт, чтобы параллельные вызовы не делили DbContext запроса.</summary>
public interface IAssistantToolRunner
{
    Task<ToolResult> RunAsync(string tool, AssistantContext ctx, JsonElement args, CancellationToken ct);
}

/// <summary>Каждый вызов — в своём scope: DbContext не потокобезопасен, а независимые инструменты идут параллельно.</summary>
public sealed class ScopedToolRunner(IServiceScopeFactory scopes) : IAssistantToolRunner
{
    public async Task<ToolResult> RunAsync(string tool, AssistantContext ctx, JsonElement args, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var instance = scope.ServiceProvider.GetServices<IAssistantTool>().Single(t => t.Name == tool);
        return await instance.ExecuteAsync(ctx, args, ct);
    }
}
