using Microsoft.AspNetCore.Http.Features;

namespace AlfaVovremya.Api;

/// <summary>
/// Размер тела запроса — как client_max_body_size 6m в frontend/nginx.conf: документ до 5 МБ плюс поля формы.
/// API доступен и в обход nginx, поэтому лимит держит сам: Kestrel (тело без Content-Length, chunked),
/// разбор формы и ранний отказ по Content-Length. Больше — 413 problem+json.
/// </summary>
public static class RequestBodyLimit
{
    public const long MaxBytes = 6 * 1024 * 1024;

    public const string Detail = "Запрос больше 6 МБ";

    public static WebApplicationBuilder AddRequestBodyLimit(this WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = MaxBytes);
        builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = MaxBytes);
        return builder;
    }

    /// <summary>
    /// 413 по-русски, откуда бы он ни пришёл: ранний отказ, обработчик ошибок или пустой ответ Kestrel на chunked-тело
    /// (его превращает в problem+json UseStatusCodePages). Свой текст метода («Файл больше 5 МБ») не трогаем.
    /// </summary>
    public static void Describe(ProblemDetailsContext context)
    {
        if (context.ProblemDetails.Status != StatusCodes.Status413PayloadTooLarge) return;
        context.ProblemDetails.Title = "Слишком большой запрос";
        context.ProblemDetails.Detail ??= Detail;
    }

    /// <summary>Заявленный размер больше лимита — отказ до чтения тела. Ошибку в problem+json превращает ProblemExceptionHandler.</summary>
    public static IApplicationBuilder UseRequestBodyLimit(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.Request.ContentLength > MaxBytes)
            throw new BadHttpRequestException(Detail, StatusCodes.Status413PayloadTooLarge);
        await next();
    });
}
