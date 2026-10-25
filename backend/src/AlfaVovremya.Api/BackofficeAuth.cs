using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.BearerToken;

namespace AlfaVovremya.Api;

/// <summary>
/// Вход сотрудников банка в бэк-офис. Учётки — из конфигурации (Backoffice:Users), токен — встроенный bearer ASP.NET Core.
/// В целевой версии вместо этого OIDC банка (docs/architecture.md §3); роль и имя аналитика приходят из токена так же.
/// </summary>
public static class BackofficeAuth
{
    public const string Policy = "Underwriter";
    public const string UnderwriterRole = "underwriter";

    public sealed record LoginRequest(string? Login, string? Password);

    public sealed record MeDto(string Name, string Role);

    private sealed record UserConfig(string Login, string Password, string Name);

    public static void AddBackofficeAuth(this IServiceCollection services)
    {
        services.AddAuthentication(BearerTokenDefaults.AuthenticationScheme)
            .AddBearerToken(o => o.BearerTokenExpiration = TimeSpan.FromHours(8));
        services.AddAuthorizationBuilder().AddPolicy(Policy, p => p.RequireRole(UnderwriterRole));
    }

    public static void MapBackofficeAuth(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/backoffice").WithTags("Бэк-офис");
        auth.MapPost("/login", (LoginRequest r, IConfiguration config) =>
            {
                var users = config.GetSection("Backoffice:Users").Get<UserConfig[]>() ?? [];
                var user = users.FirstOrDefault(u => SameText(u.Login, r.Login) && SameText(u.Password, r.Password));
                if (user is null) return Results.Problem("Неверный логин или пароль", statusCode: StatusCodes.Status401Unauthorized);
                var identity = new ClaimsIdentity(
                    [new Claim(ClaimTypes.Name, user.Name), new Claim(ClaimTypes.NameIdentifier, user.Login), new Claim(ClaimTypes.Role, UnderwriterRole)],
                    BearerTokenDefaults.AuthenticationScheme);
                return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: BearerTokenDefaults.AuthenticationScheme);
            })
            .RequireRateLimiting("login")
            .AllowAnonymous()
            .Produces<AccessTokenResponse>()
            .Problems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status429TooManyRequests)
            .WithSummary("Вход аналитика: выдаёт bearer-токен на 8 часов (демо-учётка — в README)");
        auth.MapGet("/me", (ClaimsPrincipal user) => new MeDto(user.Identity?.Name ?? "", UnderwriterRole))
            .RequiresAnalyst()
            .WithSummary("Кто вошёл в бэк-офис");
    }

    /// <summary>Имя аналитика для журнала решений — только из токена, не из заголовков запроса.</summary>
    public static string Actor(ClaimsPrincipal user) => $"Андеррайтер {user.Identity?.Name}";

    /// <summary>Сравнение за постоянное время: по времени ответа нельзя подобрать пароль посимвольно.</summary>
    private static bool SameText(string? expected, string? actual) =>
        expected is not null && actual is not null &&
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(actual)));
}
