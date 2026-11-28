using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AlfaVovremya.Application.Collection;

namespace AlfaVovremya.Infrastructure.Collection;

internal sealed record PilotProviderReply(string Reason, bool ResponseEnded = false,
    PilotTermCandidate? Candidate = null, decimal? CostRub = null, string? Receipt = null,
    int? InputTokens = null, int? OutputTokens = null, string? Advice = null);

internal sealed class PilotModelProvider(HttpClient http) : IDisposable
{
    public void Dispose() => http.Dispose();
    private static readonly Uri PaidEndpoint = new("https://routerai.ru/api/v1/chat/completions");

    internal async Task<PilotProviderReply> SendAsync(PilotTermPacket? packet, byte[] payload, string attempt,
        string? apiKey, Uri? localEndpoint, CancellationToken ct)
    {
        var local = localEndpoint is not null;
        using var request = new HttpRequestMessage(HttpMethod.Post, localEndpoint ?? PaidEndpoint);
        request.Content = new ByteArrayContent(payload);
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.ConnectionClose = true;
        request.Headers.Add("X-Request-ID", attempt);
        if (!local)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(local ? 20 : 10));
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
                return new(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "provider_auth",
                    HttpStatusCode.TooManyRequests => "provider_rate_limit",
                    >= HttpStatusCode.InternalServerError => "provider_server",
                    _ => "provider_http"
                });
            await response.Content.LoadIntoBufferAsync(16_384, timeout.Token);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token), PilotTermPacket.StrictJson);
            var reply = Parse(json.RootElement, packet, local);
            if (reply.InputTokens > PilotTermPacket.InputUpperBound(payload) || reply.OutputTokens > PilotRoutingSettings.MaxOutput)
                return reply with { Reason = "provider_token_limit", Candidate = null, Advice = null };
            return reply;
        }
        catch (OperationCanceledException) { return new(ct.IsCancellationRequested ? "canceled" : "provider_timeout"); }
        catch (HttpRequestException) { return new("provider_transport"); }
        catch (IOException) { return new("provider_transport"); }
        catch (JsonException) { return new("provider_json"); }
    }

    private static PilotProviderReply Parse(JsonElement root, PilotTermPacket? packet, bool local)
    {
        var reply = new PilotProviderReply("invalid_output");
        if (root.ValueKind != JsonValueKind.Object) return reply;
        if (String(root, "model") != (local ? PilotRoutingSettings.LocalModel : PilotRoutingSettings.Model))
            return reply with { Reason = "provider_model" };
        if (!local)
        {
            var id = String(root, "id");
            if (string.IsNullOrWhiteSpace(id) || id.Length > 200) return reply;
            reply = reply with { Receipt = id };
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                reply = reply with { InputTokens = Count(usage, "prompt_tokens"), OutputTokens = Count(usage, "completion_tokens") };
            if (id is { Length: > 0 and <= 200 } && root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object
                && Count(u, "prompt_tokens") is int input && Count(u, "completion_tokens") is int output
                && u.TryGetProperty("cost", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetDecimal(out var cost) && cost >= 0
                && (!u.TryGetProperty("currency", out var currency) || currency.ValueKind == JsonValueKind.String && currency.GetString() == "RUB"))
                reply = reply with { Receipt = id, InputTokens = input, OutputTokens = output, CostRub = cost };
        }
        string? content;
        if (local)
        {
            if (root.TryGetProperty("done", out var ended) && ended.ValueKind == JsonValueKind.True &&
                String(root, "done_reason") is "stop" or "length")
                reply = reply with { ResponseEnded = true, InputTokens = Count(root, "prompt_eval_count"),
                    OutputTokens = Count(root, "eval_count") };
            if (!root.TryGetProperty("done", out var done) || done.ValueKind != JsonValueKind.True
                || String(root, "done_reason") != "stop" || !root.TryGetProperty("message", out var message)) return reply;
            content = Content(message);
        }
        else
        {
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() != 1)
                return reply;
            var choice = choices[0];
            var finish = String(choice, "finish_reason");
            reply = reply with { ResponseEnded = finish is "stop" or "length" or "content_filter" or "tool_calls" };
            if (finish != "stop" || !choice.TryGetProperty("message", out var message)) return reply;
            content = Content(message);
        }
        if (content == null) return reply;
        try
        {
            if (packet == null)
            {
                using var document = JsonDocument.Parse(content, PilotTermPacket.StrictJson);
                var rootValue = document.RootElement;
                if (rootValue.ValueKind == JsonValueKind.Object && rootValue.EnumerateObject().Count() == 1 &&
                    String(rootValue, "action") is string action && action is "replace" or "review")
                    return reply with { Reason = "ok", Advice = action };
                return reply;
            }
            if (packet.TryValidate(content, out var candidate))
                return reply with { Candidate = candidate, Reason = !local && reply.CostRub == null ? "usage_unknown" : "ok" };
        }
        catch (JsonException) { }
        return reply;
    }

    private static string? Content(JsonElement message) => String(message, "role") == "assistant"
        && !message.TryGetProperty("tool_calls", out _) && !message.TryGetProperty("function_call", out _)
        ? String(message, "content") : null;

    private static string? String(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static int? Count(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n >= 0 ? n : null;
}
