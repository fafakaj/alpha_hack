using System.Security.Claims;
using AlfaVovremya.Application.Companies;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authorization;

namespace AlfaVovremya.Api;

/// <summary>
/// Вход клиента в кабинет компании. Токен — тот же bearer, что у бэк-офиса (ключи Data Protection в PostgreSQL),
/// с ролью client и ИНН компании. Методы кабинета пускают только токен этой же компании: ИНН из токена = ИНН из пути.
/// В демо токен выдаётся на шаге выбора компании без SMS; в целевой версии — после входа через Альфа ID или Госуслуги.
/// </summary>
public static class ClientAuth
{
    public const string Policy = "Client";
    public const string Role = "client";
    public const string InnClaim = "inn";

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
        api.MapPost("/companies/{inn}/session", async (string inn, CompanyInsightsService companies, CancellationToken ct) =>
            {
                var registration = await companies.FindAsync(inn, ct);
                var identity = new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.Name, "Клиент"),
                        new Claim(ClaimTypes.NameIdentifier, $"client:{registration.Inn}"),
                        new Claim(ClaimTypes.Role, Role),
                        new Claim(InnClaim, registration.Inn),
                    ],
                    BearerTokenDefaults.AuthenticationScheme);
                return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: BearerTokenDefaults.AuthenticationScheme);
            })
            .WithTags("Компании")
            .RequireRateLimiting("reads")
            .AllowAnonymous()
            .Produces<AccessTokenResponse>()
            .Problems(StatusCodes.Status404NotFound, StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests)
            .WithSummary("Вход в кабинет компании: bearer-токен клиента на 8 часов, привязанный к ИНН (в демо — без SMS)");
    }

    /// <summary>Метод кабинета компании: без токена — 401, токен другой компании или сотрудника — 403; оба problem+json.</summary>
    internal static TBuilder RequiresClient<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(Policy).Problems(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden);
}
