using System.Text.Json;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Api;

public static class AiReplyStream
{
    public const string MediaType = "application/x-ndjson";
    private static readonly byte[] Newline = "\n"u8.ToArray();

    public static async Task<IResult> RespondAsync<T>(HttpContext http,
        Func<Func<T, Task>?, Task<T>> answer, CancellationToken ct)
    {
        var streaming = http.Request.GetTypedHeaders().Accept?.Any(type =>
            string.Equals(type.MediaType.Value, MediaType, StringComparison.OrdinalIgnoreCase) && type.Quality != 0) == true;
        if (!streaming) return Results.Ok(await answer(null));

        var options = http.RequestServices.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
        async Task WriteAsync(T value)
        {
            if (!http.Response.HasStarted)
            {
                http.Response.ContentType = MediaType;
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["X-Accel-Buffering"] = "no";
            }
            await JsonSerializer.SerializeAsync(http.Response.Body, value, options, ct);
            await http.Response.Body.WriteAsync(Newline, ct);
            await http.Response.Body.FlushAsync(ct);
        }

        // Первая запись содержит проверенные правила. Следующая содержит итог с режимом rules или llm.
        // Права и чтение данных проверяются до первого байта ответа.
        var final = await answer(WriteAsync);
        await WriteAsync(final);
        return Results.Empty;
    }
}
