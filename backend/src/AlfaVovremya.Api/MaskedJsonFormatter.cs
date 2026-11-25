using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;

namespace AlfaVovremya.Api;

/// <summary>
/// Логи одной строкой JSON, без персональных данных (J12-R3): ИНН и счета маскируются в тексте и в исключениях,
/// тела запросов, токены и файлы в лог не пишутся вовсе. traceId — тот же, что в трассе.
/// </summary>
public sealed partial class MaskedJsonFormatter() : ConsoleFormatter(FormatterName)
{
    public const string FormatterName = "masked-json";

    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public override void Write<TState>(in LogEntry<TState> entry, IExternalScopeProvider? scopes, TextWriter output)
    {
        var message = entry.Formatter(entry.State, entry.Exception);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, Options))
        {
            json.WriteStartObject();
            json.WriteString("ts", DateTimeOffset.UtcNow.ToString("O"));
            json.WriteString("level", entry.LogLevel.ToString());
            json.WriteString("category", entry.Category);
            json.WriteString("message", Mask(message));
            if (Activity.Current is { } activity) json.WriteString("traceId", activity.TraceId.ToString());
            scopes?.ForEachScope((scope, writer) =>
            {
                if (scope is IEnumerable<KeyValuePair<string, object>> pairs && pairs.FirstOrDefault(p => p.Key == "CorrelationId").Value is { } id) writer.WriteString("requestId", id.ToString());
            }, json);
            if (entry.Exception is { } ex) json.WriteString("exception", Mask(ex.ToString()));
            json.WriteEndObject();
        }
        output.Write(System.Text.Encoding.UTF8.GetString(buffer.ToArray()));
        output.Write('\n');
    }

    /// <summary>ИНН (10 или 12 цифр) и номера счетов (20) — первые две и последние две цифры; токены bearer — целиком.</summary>
    public static string Mask(string text) => Bearer().Replace(Digits().Replace(text, m => $"{m.Value[..2]}***{m.Value[^2..]}"), "Bearer ***");

    [GeneratedRegex(@"(?<![\w.\-])(?:\d{20}|\d{12}|\d{10})(?![\w\-])")]
    private static partial Regex Digits();

    [GeneratedRegex(@"Bearer\s+[\w\-._~+/]+=*", RegexOptions.IgnoreCase)]
    private static partial Regex Bearer();
}
