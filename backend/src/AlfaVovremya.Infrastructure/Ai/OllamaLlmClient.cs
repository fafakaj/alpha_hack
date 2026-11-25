using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AlfaVovremya.Application.Ai;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Ai;

public sealed class AiOptions
{
    public const string Section = "Ai";

    /// <summary>Пусто — ИИ выключен, ассистент работает в режиме правил.</summary>
    public string? BaseUrl { get; set; }

    public string Model { get; set; } = "qwen3:4b-instruct";
    /// <summary>Дольше ответа клиент не ждёт: после таймаута — ответ по правилам.</summary>
    public int TimeoutSeconds { get; set; } = 30;
    public int MaxConcurrent { get; set; } = 2;
    public int ContextTokens { get; set; } = 4096;
    public double Temperature { get; set; } = 0.05;

    /// <summary>Потолок длины ответа: на CPU каждый токен ~0,1 с, а ответ ассистента — 3–5 предложений.</summary>
    public int MaxTokens { get; set; } = 320;

    /// <summary>Сколько не обращаться к модели после сбоя — чтобы не ждать таймаут на каждом вопросе.</summary>
    public int CooldownSeconds { get; set; } = 60;
}

/// <summary>
/// Адаптер к Ollama (локальная LLM с открытыми весами, данные клиентов не покидают контур).
/// Tool calling через /api/chat; reasoning-режим выключен (think=false) ради скорости на CPU.
/// </summary>
public sealed class OllamaLlmClient(HttpClient http, IOptions<AiOptions> options, TimeProvider clock, ILogger<OllamaLlmClient> logger) : ILlmClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private DateTimeOffset _unavailableUntil = DateTimeOffset.MinValue;
    private DateTimeOffset _lastProbe = DateTimeOffset.MinValue;
    private bool _lastProbeOk;
    // ILlmClient зарегистрирован как singleton, поэтому лимит общий для всех запросов API.
    private readonly SemaphoreSlim _slots = new(Math.Max(0, options.Value.MaxConcurrent));
    private readonly object _health = new();

    public string? Model => options.Value.Model;

    public async Task<bool> IsAvailableAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        ct.ThrowIfCancellationRequested();
        if (_slots.CurrentCount == 0) return false;
        lock (_health)
        {
            if (now < _unavailableUntil) return false;
            if (now - _lastProbe < TimeSpan.FromSeconds(30)) return _lastProbeOk;
        }
        if (!_slots.Wait(0, ct)) return false;
        var available = false;
        try
        {
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probe.CancelAfter(TimeSpan.FromSeconds(2));
            var tags = await http.GetFromJsonAsync<TagsResponse>("api/tags", Json, probe.Token);
            available = tags?.Models?.Any(m => m.Name.StartsWith(options.Value.Model, StringComparison.OrdinalIgnoreCase)) == true;
            if (!available) logger.LogInformation("Ollama доступна, но модель {Model} ещё не скачана", options.Value.Model);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            available = false;
        }
        finally
        {
            _slots.Release();
        }
        lock (_health)
        {
            _lastProbeOk = available;
            _lastProbe = now;
        }
        return available;
    }

    public async Task<LlmResponse> ChatAsync(IReadOnlyList<LlmMessage> messages, IReadOnlyList<LlmToolDefinition> tools, CancellationToken ct) =>
        await SendAsync(messages, tools, null, ct);

    /// <summary>Structured outputs Ollama: параметр format с JSON-схемой, модель не может ответить не по схеме.</summary>
    public async Task<string> CompleteJsonAsync(IReadOnlyList<LlmMessage> messages, JsonElement schema, CancellationToken ct) =>
        (await SendAsync(messages, [], schema, ct)).Content;

    private async Task<LlmResponse> SendAsync(IReadOnlyList<LlmMessage> messages, IReadOnlyList<LlmToolDefinition> tools, JsonElement? format, CancellationToken ct)
    {
        var o = options.Value;
        var request = new ChatRequest(
            o.Model,
            messages.Select(m => new ChatMessage(
                m.Role,
                m.Content,
                m.ToolCalls?.Select(c => new ToolCall(new ToolFunction(c.Name, c.Arguments))).ToList(),
                m.ToolName)).ToList(),
            tools.Count == 0 ? null : tools.Select(t => new ToolDefinition("function", new FunctionDefinition(t.Name, t.Description, t.Parameters))).ToList(),
            Stream: false,
            Think: false,
            format,
            new ChatOptions(format is null ? o.Temperature : 0, o.ContextTokens, o.MaxTokens));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(o.TimeoutSeconds));
        if (!_slots.Wait(0, ct)) throw new LlmUnavailableException("Модель занята. Используем ответ по правилам");
        try
        {
            using var response = await http.PostAsJsonAsync("api/chat", request, Json, timeout.Token);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadFromJsonAsync<ChatResponse>(Json, timeout.Token)
                ?? throw new LlmUnavailableException("Пустой ответ Ollama");
            var calls = body.Message?.ToolCalls?.Select(c => new LlmToolCall(c.Function.Name, c.Function.Arguments)).ToList() ?? [];
            return new LlmResponse(body.Message?.Content ?? string.Empty, calls);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            lock (_health) _unavailableUntil = clock.GetUtcNow().AddSeconds(o.CooldownSeconds);
            logger.LogWarning("Ollama не ответила ({Error}); {Seconds} с работаем в режиме правил", ex.Message, o.CooldownSeconds);
            throw new LlmUnavailableException("LLM недоступна", ex);
        }
        finally
        {
            _slots.Release();
        }
    }

    private sealed record ChatRequest(
        string Model,
        List<ChatMessage> Messages,
        List<ToolDefinition>? Tools,
        bool Stream,
        bool Think,
        JsonElement? Format,
        ChatOptions Options);

    private sealed record ChatOptions(double Temperature, [property: JsonPropertyName("num_ctx")] int NumCtx, [property: JsonPropertyName("num_predict")] int NumPredict);

    private sealed record ChatMessage(
        string Role,
        string? Content,
        [property: JsonPropertyName("tool_calls")] List<ToolCall>? ToolCalls = null,
        [property: JsonPropertyName("tool_name")] string? ToolName = null);

    private sealed record ToolCall(ToolFunction Function);

    private sealed record ToolFunction(string Name, JsonElement Arguments);

    private sealed record ToolDefinition(string Type, FunctionDefinition Function);

    private sealed record FunctionDefinition(string Name, string Description, JsonElement Parameters);

    private sealed record ChatResponse(ChatMessage? Message);

    private sealed record TagsResponse(List<TagModel>? Models);

    private sealed record TagModel(string Name);
}
