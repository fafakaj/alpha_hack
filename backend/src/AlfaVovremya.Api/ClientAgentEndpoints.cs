using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Notifications;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using Microsoft.AspNetCore.Mvc;

namespace AlfaVovremya.Api;

/// <summary>Клиент и агент: доступы, заявки на подтверждение. Плюс уведомления клиента и банка. Токен агента сюда не пускает (403).</summary>
public static class ClientAgentEndpoints
{
    private const string DemoUserHeader = "X-Demo-User";
    private const int NotFound = StatusCodes.Status404NotFound;
    private const int Conflict = StatusCodes.Status409Conflict;
    private const int Unprocessable = StatusCodes.Status422UnprocessableEntity;
    private const int TooManyRequests = StatusCodes.Status429TooManyRequests;

    public static void MapClientAgentApi(this RouteGroupBuilder api)
    {
        var mandates = api.MapGroup("/companies/{inn}/mandates").WithTags("Агенты клиента").RequiresClient()
            .RequireRateLimiting("client").Problems(Unprocessable, TooManyRequests);
        mandates.MapGet("", async (string inn, AgentMandateService s, AgentAgreementService agreements, TimeProvider clock, CancellationToken ct) =>
            {
                var list = await s.ListByCompanyAsync(inn, ct);
                var signed = await agreements.ByAgentAsync(ct);
                return list.Select(m => MandateDto.From(m, clock.GetUtcNow(), signed.GetValueOrDefault(m.AgentId)));
            })
            .WithSummary("Доступы агентов: запросы, действующие, отозванные и истёкшие — с номером агентского договора банка");
        mandates.MapPost("/{id:guid}/confirm", async (string inn, Guid id, MandateTermsRequest? terms, HttpContext http, AgentMandateService s, TimeProvider clock, CancellationToken ct) =>
                MandateDto.From(await s.ConfirmAsync(inn, id, http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value, ct, terms?.Selected, terms?.TermDays), clock.GetUtcNow()))
            .Problems(NotFound, Conflict)
            .WithSummary("Подтвердить доступ агента: срок считается с этого момента");
        mandates.MapPut("/{id:guid}", async (string inn, Guid id, MandateTermsRequest terms, HttpContext http, AgentMandateService s, TimeProvider clock, CancellationToken ct) =>
                MandateDto.From(await s.ChangeTermsAsync(inn, id, terms.Selected, terms.TermDays,
                    http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value, ct), clock.GetUtcNow()))
            .Problems(NotFound, Conflict).WithSummary("Изменить права или срок доступа агента");
        mandates.MapPost("/{id:guid}/renewals/{renewalId:guid}", async (string inn, Guid id, Guid renewalId, RenewalDecision r,
            [FromHeader(Name = DemoUserHeader)] string? user, AgentMandateService s, TimeProvider clock, CancellationToken ct) =>
                MandateDto.From(await s.DecideRenewalAsync(inn, id, renewalId, r.Approve, Endpoints.Actor(user), ct), clock.GetUtcNow()))
            .Problems(404, 409).WithSummary("Подтвердить или отклонить продление доступа агента");
        mandates.MapPost("/{id:guid}/revoke", async (string inn, Guid id, [FromHeader(Name = DemoUserHeader)] string? user, AgentMandateService s, TimeProvider clock, CancellationToken ct) =>
                MandateDto.From(await s.RevokeAsync(inn, id, Endpoints.Actor(user), ct), clock.GetUtcNow()))
            .Problems(NotFound, Conflict)
            .WithSummary("Отклонить запрос или отозвать доступ: действует со следующего запроса агента, его неподтверждённые заявки закрываются");

        var drafts = api.MapGroup("/companies/{inn}/applications/{id:guid}").WithTags("Агенты клиента").RequiresClient()
            .Problems(StatusCodes.Status400BadRequest, NotFound, Conflict, Unprocessable, TooManyRequests);
        drafts.MapGet("/checks", async (string inn, Guid id, LoanApplicationService s, AlfaVovremya.Application.DraftChecks.DraftCheckService checks, CancellationToken ct) =>
                await checks.SummaryForClientAsync(await s.GetOwnedAsync(inn, id, ct), ct))
            .RequireRateLimiting("client")
            .Problems(StatusCodes.Status404NotFound)
            .WithSummary("Что банк проверил в заявке агента: комплектность, условия, дубли. Без внутренних сообщений");
        drafts.MapPost("/confirm", async (string inn, Guid id, ConfirmDraftRequest r, [FromHeader(Name = DemoUserHeader)] string? user, LoanApplicationService s, CancellationToken ct) =>
            {
                var consents = r.Consents ?? throw new DomainException("Передайте согласия (consents): на запрос в БКИ, обработку персональных данных и налоговой тайны");
                return ApplicationDto.ForClient(await s.ConfirmDraftAsync(inn, id, new ConsentSet(consents.CreditBureau, consents.PersonalData, consents.TaxData), r.Revision, Endpoints.Actor(user), ct, r.AcknowledgeWarnings, r.CheckToken));
            })
            .RequireRateLimiting("submissions")
            .WithSummary("Подтвердить заявку, которую подготовил агент: согласия и редакция (agent.revision), которую видел клиент; редакция устарела — 409");
        drafts.MapPost("/return", async (string inn, Guid id, ReturnDraftRequest r, [FromHeader(Name = DemoUserHeader)] string? user, LoanApplicationService s, CancellationToken ct) =>
                ApplicationDto.ForClient(await s.ReturnDraftAsync(inn, id, r.Comment, r.Revision, Endpoints.Actor(user), ct)))
            .RequireRateLimiting("client")
            .WithSummary("Вернуть заявку агенту с комментарием. Отклонить совсем — POST …/cancel");

        var mine = api.MapGroup("/companies/{inn}/notifications").WithTags("Уведомления").RequiresClient()
            .RequireRateLimiting("client").Problems(Unprocessable, TooManyRequests);
        mine.MapGet("", (string inn, bool? unread, NotificationService s, CancellationToken ct) => ListAsync(s, Recipient.Client(inn), unread, ct))
            .WithSummary("Уведомления клиента: последние 50 и число непрочитанных");
        mine.MapPost("/{id:guid}/read", (string inn, Guid id, NotificationService s, CancellationToken ct) => ReadAsync(s, Recipient.Client(inn), id, ct))
            .Produces(StatusCodes.Status204NoContent).Problems(NotFound)
            .WithSummary("Отметить уведомление прочитанным");
        mine.MapPost("/read", (string inn, NotificationService s, CancellationToken ct) => ReadAllAsync(s, Recipient.Client(inn), ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Отметить все уведомления прочитанными");

    }

    public static void MapBankNotifications(this RouteGroupBuilder api)
    {
        api.MapGet("/backoffice/agents", async (AgentAgreementService s, CancellationToken ct) =>
                (await s.OverviewAsync(ct)).Select(BackofficeAgentDto.From))
            .WithTags("Бэк-офис").RequiresStaff(BackofficeAuth.StaffPolicy)
            .WithSummary("Агенты банка: агентский договор, налоговый режим, клиенты с доступом и вознаграждение по текущему акту");

        var bank = api.MapGroup("/backoffice/notifications").WithTags("Уведомления").RequiresAnalyst();
        bank.MapGet("", (bool? unread, NotificationService s, CancellationToken ct) => ListAsync(s, Recipient.Bank, unread, ct))
            .WithSummary("Уведомления аналитиков — общая очередь: прочитал один, прочитали все");
        bank.MapPost("/{id:guid}/read", (Guid id, NotificationService s, CancellationToken ct) => ReadAsync(s, Recipient.Bank, id, ct))
            .Produces(StatusCodes.Status204NoContent).Problems(NotFound)
            .WithSummary("Отметить уведомление прочитанным");
        bank.MapPost("/read", (NotificationService s, CancellationToken ct) => ReadAllAsync(s, Recipient.Bank, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Отметить все уведомления прочитанными");
    }

    private static async Task<NotificationsDto> ListAsync(NotificationService s, Recipient to, bool? unread, CancellationToken ct) =>
        NotificationsDto.From(await s.ListAsync(to, unread == true, ct));

    private static async Task<IResult> ReadAsync(NotificationService s, Recipient to, Guid id, CancellationToken ct)
    {
        await s.MarkReadAsync(to, id, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ReadAllAsync(NotificationService s, Recipient to, CancellationToken ct)
    {
        await s.MarkAllReadAsync(to, ct);
        return Results.NoContent();
    }
}

/// <summary>Revision — редакция заявки, которую клиент видел на экране (application.agent.revision).</summary>
public sealed record MandateTermsRequest(MandateRights[]? Rights, int? TermDays)
{
    internal MandateRights Selected => Rights?.Aggregate(MandateRights.None, (value, right) => value | right) ?? MandateRights.None;
}

public sealed record ConfirmDraftRequest(ConsentsDto? Consents, int Revision, bool AcknowledgeWarnings = false, string? CheckToken = null);

public sealed record ReturnDraftRequest(string? Comment, int Revision);

/// <summary>Агент заявки. ReceivesCommission — клиент знает, что агент получает вознаграждение от банка; сумма клиенту не раскрывается.</summary>
public sealed record ApplicationAgentDto(string Name, string Organization, int Revision, bool ReceivesCommission = true)
{
    public static ApplicationAgentDto? From(LoanApplication a) =>
        a.Channel == ApplicationChannel.Agent ? new ApplicationAgentDto(a.AgentName!, a.AgentOrganization!, a.DraftRevision) : null;
}

/// <summary>Доступ агента глазами клиента: кто, что сможет делать, до какого дня.</summary>
public sealed record MandateDto(
    Guid Id,
    string AgentName,
    string AgentOrganization,
    MandateStatus Status,
    IReadOnlyList<MandateRights> Rights,
    int TermDays,
    DateTimeOffset RequestedAt,
    DateTimeOffset? ConfirmedAt,
    DateTimeOffset ValidUntil,
    DateTimeOffset? ClosedAt,
    string? DecidedBy,
    bool AgentReceivesCommission = true,
    MandateRenewal? Renewal = null,
    AgentAgreementBriefDto? Agreement = null)
{
    private static readonly MandateRights[] Single = [MandateRights.ViewApplications, MandateRights.PrepareApplications, MandateRights.UploadDocuments];

    public static MandateDto From(AgentMandate m, DateTimeOffset now, AgentAgreement? agreement = null) => new(
        m.Id, m.AgentName, m.AgentOrganization, m.StatusAt(now), Single.Where(r => m.Rights.HasFlag(r)).ToList(),
        m.TermDays, m.RequestedAt, m.ConfirmedAt, m.ValidUntil, m.ClosedAt, m.DecidedBy, Renewal: m.RenewalAt(now),
        Agreement: agreement is null ? null : new(agreement.Number, agreement.SignedOn, agreement.LegalName, agreement.Inn));
}

/// <summary>Клиенту — чем агент подтверждает полномочия: договор с банком и сторона по нему. Условия вознаграждения — дело банка и агента.</summary>
public sealed record AgentAgreementBriefDto(string Number, DateOnly SignedOn, string LegalName, string Inn);

/// <summary>Агентский договор целиком: агенту и банку.</summary>
public sealed record AgentAgreementDto(string Number, DateOnly SignedOn, string LegalName, string Inn, string Ogrnip,
    AgentTaxRegime TaxRegime, decimal TaxRate, bool VatExempt, decimal Rate, decimal MaxAmount, int PayoutDay)
{
    public static AgentAgreementDto From(AgentAgreement a) => new(a.Number, a.SignedOn, a.LegalName, a.Inn, a.Ogrnip,
        a.TaxRegime, AgentAgreement.UsnIncomeTaxRate, true, a.Rate, a.MaxAmount, a.PayoutDay);
}

/// <summary>Агент глазами банка: договор, клиенты с доступом, начисления и текущий акт.</summary>
public sealed record BackofficeAgentDto(string AgentId, string Name, string Organization, AgentAgreementDto Agreement,
    int ActiveClients, int Accruals, decimal AccruedTotal, decimal CurrentAct, DateOnly CurrentActPayoutDue)
{
    public static BackofficeAgentDto From(AgentAgreementStats s) => new(s.Agreement.AgentId, s.Name, s.Organization,
        AgentAgreementDto.From(s.Agreement), s.ActiveClients, s.Accruals, s.AccruedTotal, s.CurrentAct, s.CurrentActPayoutDue);
}

public sealed record NotificationDto(Guid Id, string Title, string Text, DateTimeOffset CreatedAt, bool Read, Guid? ApplicationId, Guid? MandateId);

public sealed record NotificationsDto(int Unread, IReadOnlyList<NotificationDto> Items)
{
    public static NotificationsDto From(NotificationList list) => new(
        list.Unread, list.Items.Select(n => new NotificationDto(n.Id, n.Title, n.Text, n.CreatedAt, n.ReadAt is not null, n.ApplicationId, n.MandateId)).ToList());
}
