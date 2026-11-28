using AlfaVovremya.Application;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Domain.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Api;

/// <summary>Ошибки → RFC 9457 problem+json. Стектрейсы и детали реализации клиенту не уходят.</summary>
public sealed class ProblemExceptionHandler(IProblemDetailsService problems, ILogger<ProblemExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var (status, title) = exception switch
        {
            StaleVersionException => (StatusCodes.Status409Conflict, "Данные изменились — обновите страницу"),
            AiActionLimitException => (429, "Лимит действий агента"),
            DraftChecksPendingException => (409, "Проверки ещё идут"),
            DomainException => (StatusCodes.Status422UnprocessableEntity, "Нарушено бизнес-правило"),
            NotFoundException => (StatusCodes.Status404NotFound, "Не найдено"),
            ExternalSourceUnavailableException => (StatusCodes.Status503ServiceUnavailable, "Внешний источник временно недоступен"),
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, "Заявку одновременно изменили — обновите страницу"),
            DuplicateRequestException => (StatusCodes.Status409Conflict, "Такой запрос уже обрабатывается"),
            // Тело больше лимита: заявленный Content-Length или лимит Kestrel (RequestBodyLimit)
            BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => (StatusCodes.Status413PayloadTooLarge, "Слишком большой запрос"),
            BadHttpRequestException { StatusCode: 429 } => (429, "Слишком много загрузок"),
            BadHttpRequestException { StatusCode: 408 } => (408, "Истекло время загрузки"),
            BadHttpRequestException => (StatusCodes.Status400BadRequest, "Некорректный запрос"),
            _ => (StatusCodes.Status500InternalServerError, "Внутренняя ошибка"),
        };

        if (status == StatusCodes.Status500InternalServerError)
            logger.LogError(exception, "Необработанная ошибка {Path}", context.Request.Path);

        if (status == 429 && !context.Response.Headers.ContainsKey("Retry-After"))
            context.Response.Headers.RetryAfter = "3";
        if (exception is DraftChecksPendingException) context.Response.Headers.RetryAfter = "2";
        context.Response.StatusCode = status;
        var details = new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails =
            {
                Status = status,
                Title = title,
                // Текст Kestrel про размер тела — по-английски и с числом байт: 413 описывает RequestBodyLimit.Describe
                Detail = exception is DbUpdateConcurrencyException ? "Обновите заявку и повторите действие" :
                    status is StatusCodes.Status500InternalServerError or StatusCodes.Status413PayloadTooLarge ? null : exception.Message,
            },
        };
        if (exception is DraftChecksPendingException) details.ProblemDetails.Extensions["retryAfter"] = 2;
        if (exception is DraftChecksBlockedException blocked) details.ProblemDetails.Extensions["blocked"] = blocked.Messages;
        return await problems.TryWriteAsync(details);
    }
}
