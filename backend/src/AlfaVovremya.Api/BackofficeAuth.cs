using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;

namespace AlfaVovremya.Api;

/// <summary>
/// Вход сотрудников банка в бэк-офис. Учётки — из конфигурации (Backoffice:Users), токен — встроенный bearer ASP.NET Core.
/// В целевой версии вместо этого OIDC банка (docs/architecture.md §3); роль и имя аналитика приходят из токена так же.
/// </summary>
public static class BackofficeAuth
{
    public const string Policy = "Underwriter";
    /// <summary>Контент ленты: включать, выключать, менять приоритет. Решения по заявкам эта роль не принимает.</summary>
    public const string FeedEditorPolicy = "FeedEditor";
    /// <summary>Смотреть ленту и метрики пилота: аналитик и маркетинг.</summary>
    public const string StaffPolicy = "BankStaff";
    public const string UnderwriterRole = "underwriter";
    public const string MarketingRole = "marketing";

    /// <summary>Продажи: видит предложения и каналы, но не PD, балл и снимок; решений по заявкам не принимает (J1-R12).</summary>
    public const string ManagerRole = "manager";
    public const string AnyStaffPolicy = "AnyStaff";
    /// <summary>«Возможности»: предложения клиентам видят менеджер, маркетинг и кредитный аналитик (PD, балла и снимка в них нет).</summary>
    public const string OffersPolicy = "Offers";
    /// <summary>Показать предложение клиенту, передать агенту, отложить, отозвать: менеджер и кредитный аналитик.</summary>
    public const string OfferActionsPolicy = "OfferActions";

    public sealed record LoginRequest(string? Login, string? Password);

    /// <summary>Role — основная роль (для совместимости), Roles — все роли сотрудника.</summary>
    public sealed record MeDto(string Name, string Role, IReadOnlyList<string> Roles);

    /// <summary>Roles не задан — аналитик (underwriter), как было до появления ролей.</summary>
    private sealed record UserConfig(string Login, string Password, string Name, string[]? Roles = null);

    public static void AddBackofficeAuth(this IServiceCollection services)
    {
        // Токен подписан ключами Data Protection. Ключи — в общем хранилище: токен переживает перезапуск API
        // и подходит любому экземпляру (в контейнере файловая система только для чтения)
        services.AddDataProtection().SetApplicationName("alfa-vovremya");
        services.AddOptions<KeyManagementOptions>()
            .Configure<Microsoft.AspNetCore.DataProtection.Repositories.IXmlRepository>((o, repository) => o.XmlRepository = repository);
        services.AddAuthentication(BearerTokenDefaults.AuthenticationScheme)
            .AddBearerToken(o => o.BearerTokenExpiration = TimeSpan.FromHours(8));
        services.AddAuthorizationBuilder()
            .AddPolicy(Policy, p => p.RequireRole(UnderwriterRole))
            .AddPolicy(FeedEditorPolicy, p => p.RequireRole(MarketingRole))
            .AddPolicy(StaffPolicy, p => p.RequireRole(UnderwriterRole, MarketingRole))
            .AddPolicy(AnyStaffPolicy, p => p.RequireRole(UnderwriterRole, MarketingRole, ManagerRole))
            .AddPolicy(OffersPolicy, p => p.RequireRole(ManagerRole, MarketingRole, UnderwriterRole))
            .AddPolicy(OfferActionsPolicy, p => p.RequireRole(ManagerRole, UnderwriterRole));
    }

    public static void MapBackofficeAuth(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/backoffice").WithTags("Бэк-офис");
        auth.MapPost("/login", (LoginRequest r, IConfiguration config) =>
            {
                var users = config.GetSection("Backoffice:Users").Get<UserConfig[]>() ?? [];
                var user = users.FirstOrDefault(u => SameText(u.Login, r.Login) && SameText(u.Password, r.Password));
                if (user is null) return Results.Problem("Неверный логин или пароль", statusCode: StatusCodes.Status401Unauthorized);
                var roles = user.Roles is { Length: > 0 } ? user.Roles : [UnderwriterRole];
                var identity = new ClaimsIdentity(
                    [new Claim(ClaimTypes.Name, user.Name), new Claim(ClaimTypes.NameIdentifier, user.Login), .. roles.Select(r => new Claim(ClaimTypes.Role, r))],
                    BearerTokenDefaults.AuthenticationScheme);
                return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: BearerTokenDefaults.AuthenticationScheme);
            })
            .WithLoginLimit()
            .AllowAnonymous()
            .Produces<AccessTokenResponse>()
            .Problems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status429TooManyRequests)
            .WithSummary("Вход аналитика: выдаёт bearer-токен на 8 часов (демо-учётка — в README)");
        auth.MapGet("/me", (ClaimsPrincipal user) =>
            {
                var roles = user.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
                return new MeDto(user.Identity?.Name ?? "", roles.FirstOrDefault() ?? "", roles);
            })
            .Produces<MeDto>()
            .RequiresStaff(AnyStaffPolicy)
            .WithSummary("Кто вошёл в бэк-офис");
    }

    /// <summary>Имя аналитика для журнала решений — только из токена, не из заголовков запроса.</summary>
    public static string Actor(ClaimsPrincipal user) => $"Андеррайтер {user.Identity?.Name}";

    /// <summary>Логин сотрудника: имя в учётке может совпасть у двух людей, логин — нет.</summary>
    public static string Login(ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new InvalidOperationException("В токене сотрудника нет логина");

    /// <summary>Кто менял контент ленты — для аудита карточки.</summary>
    public static string Editor(ClaimsPrincipal user) => $"{user.Identity?.Name} ({string.Join(", ", user.FindAll(ClaimTypes.Role).Select(c => c.Value))})";

    /// <summary>Сравнение за постоянное время: по времени ответа нельзя подобрать пароль посимвольно.</summary>
    internal static bool SameText(string? expected, string? actual) =>
        expected is not null && actual is not null &&
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(actual)));
}
