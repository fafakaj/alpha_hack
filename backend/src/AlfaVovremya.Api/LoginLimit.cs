using System.Globalization;
using AlfaVovremya.Infrastructure.Persistence;

namespace AlfaVovremya.Api;

public sealed class SharedLoginLimitMetadata;

internal static class LoginLimit
{
    public static RouteHandlerBuilder WithLoginLimit(this RouteHandlerBuilder endpoint, bool company = false) =>
        endpoint.WithMetadata(new SharedLoginLimitMetadata()).AddEndpointFilter(async (call, next) =>
        {
            var http = call.HttpContext;
            var db = http.RequestServices.GetRequiredService<AppDbContext>();
            var config = http.RequestServices.GetRequiredService<IConfiguration>();
            var ip = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var subject = company ? $"client:{ip}:{http.Request.RouteValues["inn"]}" : $"staff:{ip}";
            return await LoginWindows.TryTakeAsync(db, subject, config.GetValue("RateLimits:LoginPerMinute", 10), TimeSpan.FromMinutes(1), http.RequestAborted)
                ? await next(call) : Rejected(http, 60);
        });

    public static IResult Rejected(HttpContext http, int seconds)
    {
        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        return Results.Problem("Слишком много попыток входа. Повторите позже", title: "Слишком много запросов", statusCode: StatusCodes.Status429TooManyRequests);
    }
}
