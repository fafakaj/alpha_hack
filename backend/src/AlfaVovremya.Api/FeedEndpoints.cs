using System.Security.Claims;
using AlfaVovremya.Application.Feed;

namespace AlfaVovremya.Api;

public sealed record FeedEventDto(string CardId, FeedEventKind Kind, Guid? ApplicationId);

public sealed record FeedEventsRequest(IReadOnlyList<FeedEventDto>? Events);

public sealed record FeedCardSettingsRequest(bool Enabled, int Priority);

/// <summary>Материал ленты для бэк-офиса: содержимое, условия показа, настройки банка и кто их менял.</summary>
public sealed record FeedCardDto(
    string Id,
    FeedKind Kind,
    string Title,
    string Body,
    string? Source,
    int Priority,
    bool Enabled,
    FeedAudience Audience,
    FeedAction? Action,
    IReadOnlyList<FeedBoost> Boosts,
    DateOnly? StartsOn,
    DateOnly? EndsOn,
    DateTimeOffset? UpdatedAt,
    string? UpdatedBy)
{
    public static FeedCardDto From(FeedCard c) => new(
        c.Id, c.Kind, c.Title, c.Body, c.Source, c.Priority, c.Enabled, c.Audience, c.Action, c.Boosts, c.StartsOn, c.EndsOn, c.UpdatedAt, c.UpdatedBy);
}

/// <summary>Лента клиента (правила на сервере, контент — данные), её события и управление контентом в бэк-офисе.</summary>
public static class FeedEndpoints
{
    public static void MapFeedApi(this RouteGroupBuilder api)
    {
        var companies = api.MapGroup("/companies/{inn}/feed").WithTags("Лента").RequiresClient()
            .RequireRateLimiting("client").Problems(StatusCodes.Status429TooManyRequests);
        companies.MapGet("", (string inn, FeedService s, CancellationToken ct) => s.BuildAsync(inn, ct))
            .Problems(StatusCodes.Status404NotFound, StatusCodes.Status422UnprocessableEntity, StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Персональная лента: сигналы профиля и карточки с причинами «почему я это вижу»");
        companies.MapPost("/events", async (string inn, FeedEventsRequest r, FeedService s, CancellationToken ct) =>
            {
                var events = (r.Events ?? []).Select(e => new FeedEventInput(e.CardId, e.Kind, e.ApplicationId)).ToList();
                await s.RecordAsync(inn, events, ct);
                return Results.NoContent();
            })
            .RequireRateLimiting("simulations")
            .Produces(StatusCodes.Status204NoContent)
            .Problems(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests)
            .WithSummary("События ленты: IMPRESSION, CLICK, DISMISS (карточка больше не показывается), APPLY (заявка из карточки, applicationId)");

    }

    public static void MapBankFeedApi(this RouteGroupBuilder api)
    {
        var backoffice = api.MapGroup("/backoffice").WithTags("Бэк-офис");
        backoffice.MapGet("/feed/cards", async (FeedService s, CancellationToken ct) =>
                (await s.ListCardsAsync(ct)).Select(FeedCardDto.From))
            .RequiresStaff(BackofficeAuth.StaffPolicy)
            .WithSummary("Материалы ленты с условиями показа и настройками банка");
        backoffice.MapPost("/feed/cards/{id}", async (string id, FeedCardSettingsRequest r, ClaimsPrincipal user, FeedService s, CancellationToken ct) =>
                FeedCardDto.From(await s.ConfigureCardAsync(id, r.Enabled, r.Priority, BackofficeAuth.Editor(user), ct)))
            .RequiresStaff(BackofficeAuth.FeedEditorPolicy)
            .Problems(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Включить или выключить карточку и задать базовый приоритет 0–100 (роль marketing)");
    }
}
