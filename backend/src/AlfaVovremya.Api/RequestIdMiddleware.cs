using Microsoft.Extensions.Primitives;

namespace AlfaVovremya.Api;

/// <summary>
/// Сквозной идентификатор запроса (correlation id). Заголовок <c>X-Request-Id</c> принимаем от клиента или прокси,
/// иначе создаём свой. Он же — <c>HttpContext.TraceIdentifier</c>, заголовок ответа, поле <c>CorrelationId</c>
/// в scope логов и <c>traceId</c> в problem+json: по номеру из ответа находятся строки лога этого запроса.
/// Стоит перед обработчиком ошибок: тот очищает заголовки ответа, поэтому заголовок пишется при старте ответа.
/// </summary>
public sealed class RequestIdMiddleware(RequestDelegate next, ILogger<RequestIdMiddleware> logger)
{
    public const string Header = "X-Request-Id";

    public async Task InvokeAsync(HttpContext context)
    {
        var requestId = Resolve(context.Request.Headers[Header]);
        context.TraceIdentifier = requestId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[Header] = requestId;
            return Task.CompletedTask;
        });
        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = requestId }))
            await next(context);
    }

    /// <summary>
    /// Входящий идентификатор берём, только если он один, не длиннее 64 символов и из букв, цифр, «-», «_», «.»:
    /// иначе через заголовок можно подделать строки лога. Свой — 32 шестнадцатеричных символа.
    /// </summary>
    public static string Resolve(StringValues incoming) =>
        incoming is [{ Length: > 0 and <= 64 } value] && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
            ? value
            : Guid.NewGuid().ToString("N");

    /// <summary>traceId в problem+json — тот же идентификатор, что в заголовке ответа (по умолчанию там был бы id трассировки).</summary>
    public static void AddTraceId(ProblemDetailsContext context) =>
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
}
