using AlfaVovremya.Application.Ai;
using AlfaVovremya.Application.AiAgent;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Api;

public sealed record AiAgentReplyDto(string Text, IReadOnlyList<string> Steps, IReadOnlyList<string> Questions, ApplicationDto? Draft,
    IReadOnlyList<DossierField> Dossier, FileReading? File, bool Ready, AiCashbackTerms? Cashback, string Mode, string? Model)
{
    public static AiAgentReplyDto From(AiAgentReply r, string? model) => new(r.Text, r.Steps, r.Questions,
        r.Draft is null ? null : ApplicationDto.ForClient(r.Draft), r.Dossier, r.File, r.Ready, r.Cashback, r.Mode, r.Mode == "llm" ? model : null);
}

public sealed record CashbackDto(Guid ApplicationId, string Number, int TrancheNo, decimal BaseAmount, decimal Rate, decimal Amount, DateTimeOffset AccruedAt);

/// <summary>Вкладка «ИИ-ассистент»: условия акции, заявки, поданные через ИИ-ассистента, и начисленные возвраты.</summary>
public sealed record AiAgentOverviewDto(AiCashbackTerms? Promo, IReadOnlyList<ApplicationDto> Applications, IReadOnlyList<CashbackDto> Cashbacks, decimal CashbackTotal);

/// <summary>ИИ-ассистент банка в кабинете клиента: собирает досье вместо агента-посредника. Отправляет заявку клиент — обычным подтверждением черновика.</summary>
public static class AiAgentEndpoints
{
    private const string DemoUserHeader = "X-Demo-User";
    private const int BadRequest = StatusCodes.Status400BadRequest;
    private const int NotFound = StatusCodes.Status404NotFound;
    private const int Conflict = StatusCodes.Status409Conflict;
    private const int Unprocessable = StatusCodes.Status422UnprocessableEntity;
    private const int TooManyRequests = StatusCodes.Status429TooManyRequests;

    public static void MapAiAgentApi(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/companies/{inn}/ai-agent").WithTags("ИИ-ассистент").RequiresClient();

        group.MapGet("", async (string inn, AiCreditAgent agent, LoanApplicationService applications, AppDbContext db, CancellationToken ct) =>
            {
                var company = new Inn(inn).Value;
                var mine = (await applications.ListByCompanyAsync(company, ct))
                    .Where(a => a.Source == ApplicationSource.AiAgent && a.Status != ApplicationStatus.Draft)
                    .OrderByDescending(a => a.CreatedAt).ToList();
                var numbers = mine.ToDictionary(a => a.Id, a => $"A-{a.Number}");
                var cashbacks = (await db.ClientCashbacks.AsNoTracking().Where(c => c.CompanyInn == company).ToListAsync(ct))
                    .OrderByDescending(c => c.AccruedAt)
                    .Select(c => new CashbackDto(c.ApplicationId, numbers.GetValueOrDefault(c.ApplicationId, ""), c.TrancheNo, c.BaseAmount, c.Rate, c.Amount, c.AccruedAt))
                    .ToList();
                return new AiAgentOverviewDto(agent.Terms(), mine.Select(ApplicationDto.ForClient).ToList(), cashbacks, cashbacks.Sum(c => c.Amount));
            })
            .RequireRateLimiting("client")
            .Problems(Unprocessable, TooManyRequests)
            .WithSummary("Условия акции, заявки через ИИ-ассистента и начисленные возвраты");

        group.MapGet("/dossiers/{draftId:guid}", async (string inn, Guid draftId, AiCreditAgent agent, ILlmClient llm, CancellationToken ct) =>
                AiAgentReplyDto.From(await agent.GetAsync(inn, draftId, ct), llm.Model))
            .RequireRateLimiting("client")
            .Problems(NotFound, Unprocessable, TooManyRequests)
            .WithSummary("Досье, которое собирает ИИ-ассистент: поля, источники и чего не хватает");

        group.MapPost("/dossiers/{draftId:guid}/messages", async (string inn, Guid draftId, [FromForm] string? message, IFormFile? file,
                [FromHeader(Name = DemoUserHeader)] string? user, AiCreditAgent agent, ILlmClient llm, CancellationToken ct) =>
            {
                AiAgentFile? upload = null;
                if (file is not null)
                {
                    if (file.Length > DocumentPolicy.MaxSizeBytes) return Results.Problem("Файл больше 5 МБ", statusCode: StatusCodes.Status413PayloadTooLarge);
                    using var buffer = new MemoryStream();
                    await file.CopyToAsync(buffer, ct);
                    upload = new AiAgentFile(file.FileName, file.ContentType, buffer.ToArray());
                }
                var reply = await agent.TurnAsync(inn, new AiAgentTurn(draftId, message, upload), Endpoints.Actor(user), ct);
                return Results.Ok(AiAgentReplyDto.From(reply, llm.Model));
            })
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .Produces<AiAgentReplyDto>()
            .RequireRateLimiting("assistant")
            .Problems(BadRequest, NotFound, Conflict, StatusCodes.Status413PayloadTooLarge, Unprocessable, TooManyRequests)
            .WithSummary("Сообщение ИИ-ассистенту: текст и/или файл (выписка 1С/CSV читается сразу). Агент обновляет досье и задаёт вопросы; сам ничего не отправляет");
    }
}
