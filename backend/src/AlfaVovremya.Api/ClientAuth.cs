using System.Collections.Concurrent;
using System.Security.Claims;
using AlfaVovremya.Application;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Api;

/// <summary>
/// Вход клиента в кабинет компании. ИНН публичен, поэтому вход — по паролю: у демо-компаний — пароль стенда
/// (ClientAuth:DemoPassword, в compose CLIENT_DEMO_PASSWORD), у новой компании из онбординга — свой, заданный
/// при регистрации (хэш PBKDF2 в client_credentials). Токен — тот же bearer, что у бэк-офиса (ключи Data Protection
/// в бакете S3), с ролью client и ИНН. Методы кабинета пускают только токен этой же компании: ИНН из токена = ИНН из пути.
/// В целевой версии вместо пароля — вход через Альфа ID или Госуслуги.
/// </summary>
public static class ClientAuth
{
    public const string Policy = "Client";
    public const string Role = "client";
    public const string InnClaim = "inn";
    public const int MinPasswordLength = 8;

    public sealed record PasswordRequest(string? Password);

    private static readonly PasswordHasher<string> Hasher = new();

    /// <summary>Хэш для ИНН без кабинета: проверка идёт столько же, сколько настоящая, — по времени ответа не узнать, есть ли кабинет.</summary>
    private static readonly string DummyHash = Hasher.HashPassword("", Guid.NewGuid().ToString());

    private const string WrongPassword = "Неверный пароль или кабинет ещё не создан";

    /// <summary>
    /// Неверные пароли на ИНН — независимо от адреса: лимит запросов считает адрес и ИНН, а распределённый перебор
    /// приходит каждый раз с нового адреса. После MaxFailures за окно вход в этот кабинет закрыт до конца окна.
    /// Счётчик в памяти экземпляра; при нескольких репликах — в Redis или на шлюзе.
    /// </summary>
    public const int MaxFailures = 20;
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(15);
    private static readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Since)> Failures = new();

    /// <summary>ИНН из токена совпадает с ИНН в пути запроса.</summary>
    private sealed class SameCompany : AuthorizationHandler<SameCompany>, IAuthorizationRequirement
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, SameCompany requirement)
        {
            if (context.Resource is HttpContext http
                && http.Request.RouteValues.TryGetValue("inn", out var inn)
                && context.User.IsInRole(Role)
                && context.User.FindFirst(InnClaim)?.Value is { } own
                && own == inn as string)
                context.Succeed(requirement);
            return Task.CompletedTask;
        }
    }

    public static void AddClientAuth(this IServiceCollection services)
    {
        var sameCompany = new SameCompany();
        services.AddSingleton<IAuthorizationHandler>(sameCompany);
        services.AddAuthorizationBuilder().AddPolicy(Policy, p => p.RequireAuthenticatedUser().AddRequirements(sameCompany));
    }

    public static void MapClientSession(this RouteGroupBuilder api)
    {
        api.MapPost("/companies/{inn}/session", async (string inn, PasswordRequest r, AppDbContext db, CompanyInsightsService companies, IConfiguration config, TimeProvider clock, CancellationToken ct) =>
            {
                var company = new Inn(inn).Value;
                var password = RequirePassword(r.Password);
                var now = clock.GetUtcNow();
                if (Failures.TryGetValue(company, out var failed) && now - failed.Since < FailureWindow && failed.Count >= MaxFailures)
                    return Results.Problem("Слишком много неверных паролей для этого кабинета — вход закрыт на 15 минут",
                        title: "Слишком много запросов", statusCode: StatusCodes.Status429TooManyRequests);
                var credential = await db.ClientCredentials.AsNoTracking().SingleOrDefaultAsync(c => c.Inn == company, ct);
                var ok = credential is not null
                    ? Hasher.VerifyHashedPassword(company, credential.PasswordHash, password) != PasswordVerificationResult.Failed
                    : config.GetValue<bool>("Demo:Enabled") && config["ClientAuth:DemoPassword"] is { Length: > 0 } demo && await IsDemoAsync(company, companies, config, ct)
                        ? BackofficeAuth.SameText(demo, password)
                        : Hasher.VerifyHashedPassword(company, DummyHash, password) == PasswordVerificationResult.Success;
                if (ok)
                {
                    Failures.TryRemove(company, out _);
                    return SignIn(company);
                }
                Failures.AddOrUpdate(company, (1, now), (_, f) => now - f.Since < FailureWindow ? (f.Count + 1, f.Since) : (1, now));
                return Results.Problem(WrongPassword, statusCode: StatusCodes.Status401Unauthorized);
            })
            .WithTags("Компании")
            .RequireRateLimiting("client-login")
            .AllowAnonymous()
            .Produces<AccessTokenResponse>()
            .Problems(StatusCodes.Status401Unauthorized, StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests)
            .WithSummary("Вход в кабинет компании по паролю: bearer-токен клиента на 8 часов, привязанный к ИНН (у демо-компаний — пароль стенда)");

        api.MapPost("/companies/{inn}/registration", async (string inn, PasswordRequest r, IServiceScopeFactory scopes, CompanyInsightsService companies, IBorrowerDataGateway gateway, IConfiguration config, TimeProvider clock, CancellationToken ct) =>
            {
                var company = new Inn(inn).Value;
                var password = RequirePassword(r.Password);
                if (password.Length < MinPasswordLength)
                    throw new DomainException($"Пароль — не короче {MinPasswordLength} символов");
                await companies.FindAsync(company, ct);
                if (await IsDemoAsync(company, companies, config, ct) ||
                    !config.GetValue<bool>("Demo:Enabled") && (await gateway.GetAccountProfileAsync(company, ct)).HasStatements)
                    return AlreadyRegistered();
                var hash = Hasher.HashPassword(company, password);
                for (var attempt = 0; ; attempt++)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    if (await db.ClientCredentials.AnyAsync(c => c.Inn == company, ct)) return AlreadyRegistered();
                    db.ClientCredentials.Add(new ClientCredential { Inn = company, PasswordHash = hash, CreatedAt = clock.GetUtcNow() });
                    try
                    {
                        await db.SaveChangesAsync(ct);
                        return SignIn(company);
                    }
                    catch (S3CommitConflictException) when (attempt < 7)
                    {
                        // Another S3 writer won. Recheck this company's registration in the next revision.
                        await Endpoints.WaitForWriterAsync(attempt, ct);
                    }
                    catch (DbUpdateException ex) when (ex.GetBaseException() is
                        Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation } or
                        Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 1555 or 2067 })
                    {
                        return AlreadyRegistered();
                    }
                }
            })
            .WithTags("Компании")
            .RequireRateLimiting("client-login")
            .AllowAnonymous()
            .Produces<AccessTokenResponse>()
            .Problems(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests)
            .WithSummary("Регистрация кабинета новой компании: первый вход задаёт пароль (от 8 символов), дальше вход только с ним; занятый ИНН — 409");
    }

    private static string RequirePassword(string? password) =>
        string.IsNullOrEmpty(password) ? throw new DomainException("Укажите пароль кабинета") : password;

    private static async Task<bool> IsDemoAsync(string inn, CompanyInsightsService companies, IConfiguration config, CancellationToken ct)
    {
        if ((await companies.ListDemoCompaniesAsync(ct)).Any(c => c.Inn == inn)) return true;
        if (!config.GetValue<bool>("Demo:SyntheticClients")) return false;
        try { return (await companies.FindAsync(inn, ct)).Synthetic; }
        catch (NotFoundException) { return false; }
    }

    private static IResult AlreadyRegistered() =>
        Results.Problem("Кабинет этой компании уже создан — войдите с паролем", statusCode: StatusCodes.Status409Conflict);

    private static IResult SignIn(string inn)
    {
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, "Клиент"),
                new Claim(ClaimTypes.NameIdentifier, $"client:{inn}"),
                new Claim(ClaimTypes.Role, Role),
                new Claim(InnClaim, inn),
            ],
            BearerTokenDefaults.AuthenticationScheme);
        return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: BearerTokenDefaults.AuthenticationScheme);
    }

    /// <summary>Метод кабинета компании: без токена — 401, токен другой компании или сотрудника — 403; оба problem+json.</summary>
    internal static TBuilder RequiresClient<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(Policy).Problems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden);
}
