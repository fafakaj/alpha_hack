using System.Text.Json;

namespace AlfaVovremya.Application.Ai;

// Порт к языковой модели. Реализация — Ollama с open-weights моделью (Infrastructure).
// Домен и решения по кредиту от LLM не зависят: модель только объясняет и помогает найти нужное.

public sealed record LlmToolCall(string Name, JsonElement Arguments);

public sealed record LlmMessage(string Role, string Content, IReadOnlyList<LlmToolCall>? ToolCalls = null, string? ToolName = null)
{
    public static LlmMessage System(string content) => new("system", content);
    public static LlmMessage User(string content) => new("user", content);
    public static LlmMessage Assistant(string content, IReadOnlyList<LlmToolCall>? calls = null) => new("assistant", content, calls);
    public static LlmMessage Tool(string name, string content) => new("tool", content, ToolName: name);
}

public sealed record LlmToolDefinition(string Name, string Description, JsonElement Parameters);

public sealed record LlmResponse(string Content, IReadOnlyList<LlmToolCall> ToolCalls);

public interface ILlmClient
{
    /// <summary>Название модели для UI («qwen3:4b, локально»). null — LLM не настроена.</summary>
    string? Model { get; }

    /// <summary>Быстрая проверка без долгого ожидания: настроена и недавно отвечала.</summary>
    Task<bool> IsAvailableAsync(CancellationToken ct);

    Task<LlmResponse> ChatAsync(IReadOnlyList<LlmMessage> messages, IReadOnlyList<LlmToolDefinition> tools, CancellationToken ct);
}

/// <summary>LLM не ответила или ответила не по формату — вызывающий код переходит на правила.</summary>
public sealed class LlmUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Заглушка, когда ИИ выключен конфигурацией.</summary>
public sealed class DisabledLlmClient : ILlmClient
{
    public string? Model => null;

    public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(false);

    public Task<LlmResponse> ChatAsync(IReadOnlyList<LlmMessage> messages, IReadOnlyList<LlmToolDefinition> tools, CancellationToken ct) =>
        throw new LlmUnavailableException("ИИ отключён конфигурацией");
}

public static class LlmText
{
    /// <summary>Убирает «размышления» reasoning-моделей и ограничивает длину ответа.</summary>
    public static string Clean(string text, int maxLength = 1500)
    {
        var cleaned = text;
        var start = cleaned.IndexOf("<think>", StringComparison.Ordinal);
        while (start >= 0)
        {
            var end = cleaned.IndexOf("</think>", start, StringComparison.Ordinal);
            cleaned = end < 0 ? cleaned[..start] : cleaned[..start] + cleaned[(end + "</think>".Length)..];
            start = cleaned.IndexOf("<think>", StringComparison.Ordinal);
        }
        cleaned = cleaned.Trim();
        return cleaned.Length > maxLength ? cleaned[..maxLength].TrimEnd() + "…" : cleaned;
    }
}
