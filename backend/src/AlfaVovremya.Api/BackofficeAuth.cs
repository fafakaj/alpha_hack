using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using AlfaVovremya.Application;
using AlfaVovremya.Domain.Common;
using Microsoft.AspNetCore.Authentication.BearerToken;

namespace AlfaVovremya.Api;

/// <summary>
/// Вход в прототипе. Сотрудник банка — логин и пароль из конфигурации (Backoffice:Users), роль underwriter.
/// Клиент — демо-вход по ИНН (имитация Альфа ID / OIDC банка без SMS — их кейс запрещает): токен с ролью client
/// и ИНН компании; все запросы кабинета сверяют ИНН в пути с ИНН из токена. Токен — встроенный bearer ASP.NET Core.
/// В целевой версии оба входа — OIDC банка (docs/architecture.md §3), роль, имя и ИНН приходят из токена так же.
/// </summary>
public static class BackofficeAuth
{
    public const string Policy = "Underwriter";
    public const string ClientPolicy = "Client";
    public const string UnderwriterRole = "underwriter";
    public const string ClientRole = "client";
    public const string InnClaim = "inn";

    public sealed record LoginRequest(string? Login, string? Password);

    public sealed record ClientLoginRequest(string? Inn);

    public sealed record MeDto(string Name, string Role);

    public sealed record ClientMeDto(string Name, string Role, string Inn, string CompanyName);

    private sealed record UserConfig(string Login, string Password, string Name);

    public static void AddBackofficeAuth(this IServiceCollection services)
    {
        services.AddAuthentication(BearerTokenDefaults.AuthenticationScheme)
            .AddBearerToken(o => o.BearerTokenExpiration = TimeSpan.FromHours(8));
        services.AddAuthorizationBuilder()
            .AddPolicy(Policy, p => p.RequireRole(UnderwriterRole))
            .AddPolicy(ClientPolicy, p => p.RequireRole(ClientRole, UnderwriterRole));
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
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithSummary("Вход аналитика: выдаёт bearer-токен на 8 часов (демо-учётка — в README)");
        auth.MapGet("/me", (ClaimsPrincipal user) => new MeDto(user.Identity?.Name ?? "", UnderwriterRole))
            .RequireAuthorization(Policy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithSummary("Кто вошёл в бэк-офис");

        var client = api.MapGroup("/auth").WithTags("Вход клиента");
        client.MapPost("/demo-login", async (ClientLoginRequest r, IBorrowerDataGateway gateway, CancellationToken ct) =>
            {
                var inn = new Inn(r.Inn ?? "");
                var registration = await gateway.FindRegistrationAsync(inn.Value, ct)
                    ?? throw new NotFoundException($"Компания с ИНН {inn} не найдена в ЕГРЮЛ/ЕГРИП");
                var demo = (await gateway.ListDemoCompaniesAsync(ct)).FirstOrDefault(c => c.Inn == inn.Value);
                var name = demo?.UserName is { Length: > 0 } person ? person : registration.Director;
                var identity = new ClaimsIdentity(
                    [new Claim(ClaimTypes.Name, name), new Claim(ClaimTypes.Role, ClientRole), new Claim(InnClaim, inn.Value), new Claim("company", registration.Name)],
                    BearerTokenDefaults.AuthenticationScheme);
                return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: BearerTokenDefaults.AuthenticationScheme);
            })
            .RequireRateLimiting("login")
            .AllowAnonymous()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Демо-вход клиента по ИНН: bearer-токен с ИНН компании (в целевой версии — OIDC банка)");
        client.MapGet("/me", (ClaimsPrincipal user) =>
                new ClientMeDto(user.Identity?.Name ?? "", ClientRole, user.FindFirstValue(InnClaim) ?? "", user.FindFirstValue("company") ?? ""))
            .RequireAuthorization(ClientPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithSummary("Кто вошёл в кабинет");
    }

    /// <summary>Имя аналитика для журнала решений — только из токена, не из заголовков запроса.</summary>
    public static string Actor(ClaimsPrincipal user) => $"Андеррайтер {user.Identity?.Name}";

    /// <summary>Кто действует в кабинете — из токена клиента.</summary>
    public static string ClientActor(ClaimsPrincipal user) =>
        user.IsInRole(UnderwriterRole) ? Actor(user) : user.Identity?.Name is { Length: > 0 } name ? name : "Клиент";

    /// <summary>Компания из пути принадлежит вошедшему клиенту (аналитику доступны все). Иначе — 404, чтобы не раскрывать чужие данные.</summary>
    public static bool Owns(ClaimsPrincipal user, string inn) =>
        user.IsInRole(UnderwriterRole) || string.Equals(user.FindFirstValue(InnClaim), inn.Trim(), StringComparison.Ordinal);

    /// <summary>Сравнение за постоянное время: по времени ответа нельзя подобрать пароль посимвольно.</summary>
    private static bool SameText(string? expected, string? actual) =>
        expected is not null && actual is not null &&
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(actual)));
}
