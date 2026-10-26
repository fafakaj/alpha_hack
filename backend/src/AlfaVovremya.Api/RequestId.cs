namespace AlfaVovremya.Api;

/// <summary>
/// Сквозной идентификатор запроса. Берём <c>X-Request-Id</c> от nginx или клиента (если он похож на идентификатор),
/// иначе создаём свой. Он возвращается в ответе, попадает в scope логов (CorrelationId) и в traceId ошибок problem+json.
/// </summary>
public sealed class RequestId(RequestDelegate next, ILogger<RequestId> logger)
{
    public const string Header = "X-Request-Id";

    public async Task InvokeAsync(HttpContext context)
    {
        var id = context.Request.Headers[Header].FirstOrDefault() is { } incoming && IsSafe(incoming)
            ? incoming
            : Guid.NewGuid().ToString("N");
        context.TraceIdentifier = id;
        // Перед отправкой: обработчик ошибок очищает заголовки ответа
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[Header] = id;
            return Task.CompletedTask;
        });
        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
            await next(context);
    }

    /// <summary>Чужое значение попадает в логи и заголовки — только короткое и из безопасных символов.</summary>
    private static bool IsSafe(string value) =>
        value.Length is > 0 and <= 64 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');
}
