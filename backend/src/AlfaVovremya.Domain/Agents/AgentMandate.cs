using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Domain.Agents;

/// <summary>Агент, от имени которого идёт действие. Данные — из каталога агентов, а не из запроса.</summary>
public sealed record AgentRef(string Id, string Name, string Organization)
{
    /// <summary>Автор действия в журнале заявки.</summary>
    public string Actor => $"Агент {Name}";
}

public enum MandateStatus
{
    /// <summary>Агент запросил доступ, клиент ещё не ответил.</summary>
    Pending,
    Active,

    /// <summary>Клиент отклонил запрос или отозвал доступ.</summary>
    Revoked,

    /// <summary>Вышел срок доступа или срок ответа на запрос.</summary>
    Expired,
}

[Flags]
public enum MandateRights
{
    None = 0,
    ViewApplications = 1,
    PrepareApplications = 2,
    UploadDocuments = 4,
    All = ViewApplications | PrepareApplications | UploadDocuments,
}

public sealed record MandateTermsChanged(MandateRights Before, MandateRights After, DateTimeOffset OldUntil,
    DateTimeOffset NewUntil, string Actor, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record MandateRenewal(Guid Id, int Days, DateTimeOffset RequestedAt, DateTimeOffset ProposedUntil);
public enum MandateChange { StatusChanged, RenewalRequested, RenewalConfirmed, RenewalDeclined }
public sealed record MandateChanged(Guid MandateId, MandateStatus Status, DateTimeOffset OccurredAt,
    MandateChange Change = MandateChange.StatusChanged, DateTimeOffset? ProposedUntil = null) : IDomainEvent;

/// <summary>
/// Доступ агента к клиенту банка: агент запрашивает, клиент подтверждает, срок ограничен, отозвать можно в любой момент.
/// Право проверяется по этой записи на каждый запрос, а не по токену: отзыв действует сразу.
/// </summary>
public sealed class AgentMandate : AggregateRoot
{
    public const int DefaultTermDays = 90;
    public const int MaxTermDays = 365;

    /// <summary>Сколько запрос ждёт ответа клиента.</summary>
    public const int RequestLifetimeDays = 14;

    private AgentMandate()
    {
        // для EF Core
        AgentId = AgentName = AgentOrganization = CompanyInn = string.Empty;
    }

    public Guid Id { get; private set; }
    public string AgentId { get; private set; }
    public string AgentName { get; private set; }
    public string AgentOrganization { get; private set; }
    public string CompanyInn { get; private set; }
    public MandateRights Rights { get; private set; }
    public int TermDays { get; private set; }

    /// <summary>Сохранённый статус. Истечение срока наступает само — действующий статус даёт <see cref="StatusAt"/>.</summary>
    public MandateStatus Status { get; private set; }
    public DateTimeOffset RequestedAt { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }

    /// <summary>До какого момента действует запрос (Pending) или доступ (Active).</summary>
    public DateTimeOffset ValidUntil { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>Кто из клиента подтвердил, отклонил или отозвал — подпись для журнала.</summary>
    public string? DecidedBy { get; private set; }
    public uint Version { get; private set; }

    public MandateRenewal? PendingRenewal { get; private set; }

    public MandateRenewal? RenewalAt(DateTimeOffset now) =>
        StatusAt(now) == MandateStatus.Active && PendingRenewal is { } pending && now < pending.RequestedAt.AddDays(RequestLifetimeDays)
            ? pending : null;

    public void RequestRenewal(int days, DateTimeOffset now)
    {
        Ensure(MandateStatus.Active, now, "Продлить можно только действующий доступ");
        if (days is < 1 or > MaxTermDays) throw new DomainException($"Срок продления — от 1 до {MaxTermDays} дней");
        if (RenewalAt(now) is { } pending)
        {
            if (pending.Days == days) return;
            throw new DomainException("Клиент ещё рассматривает запрос на продление");
        }
        PendingRenewal = new(Guid.CreateVersion7(now), days, now, ValidUntil.AddDays(days));
        Raise(new MandateChanged(Id, Status, now, MandateChange.RenewalRequested, PendingRenewal.ProposedUntil));
    }

    public void DecideRenewal(Guid requestId, bool approve, string actor, DateTimeOffset now)
    {
        if (RenewalAt(now) is not { } renewal || renewal.Id != requestId)
            throw new StaleVersionException("Запрос на продление уже не действует. Обновите список доступов");
        if (approve)
        {
            ValidUntil = renewal.ProposedUntil;
            DecidedBy = actor;
        }
        PendingRenewal = null;
        Raise(new MandateChanged(Id, Status, now, approve ? MandateChange.RenewalConfirmed : MandateChange.RenewalDeclined));
    }

    public AgentRef Agent => new(AgentId, AgentName, AgentOrganization);

    public static AgentMandate Request(AgentRef agent, Inn companyInn, MandateRights rights, int termDays, DateTimeOffset now)
    {
        if (!rights.HasFlag(MandateRights.ViewApplications) || (rights & ~MandateRights.All) != 0)
            throw new DomainException("Укажите право просмотра заявок и нужные дополнительные права");
        if (termDays is < 1 or > MaxTermDays)
            throw new DomainException($"Срок доступа — от 1 до {MaxTermDays} дней");
        var mandate = new AgentMandate
        {
            Id = Guid.CreateVersion7(now),
            AgentId = agent.Id,
            AgentName = agent.Name,
            AgentOrganization = agent.Organization,
            CompanyInn = companyInn.Value,
            Rights = rights,
            TermDays = termDays,
            Status = MandateStatus.Pending,
            RequestedAt = now,
            ValidUntil = now.AddDays(RequestLifetimeDays),
        };
        mandate.Raise(new MandateChanged(mandate.Id, MandateStatus.Pending, now));
        return mandate;
    }

    public MandateStatus StatusAt(DateTimeOffset now) =>
        Status is MandateStatus.Pending or MandateStatus.Active && now >= ValidUntil ? MandateStatus.Expired : Status;

    /// <summary>Доступ действует сейчас и включает это право.</summary>
    public bool Allows(MandateRights right, DateTimeOffset now) =>
        StatusAt(now) == MandateStatus.Active && (Rights & right) == right;

    /// <summary>Клиент подтверждает доступ: срок считается с этого момента.</summary>
    public void Confirm(string actor, DateTimeOffset now, MandateRights? rights = null, int? days = null)
    {
        Ensure(MandateStatus.Pending, now, "Подтвердить можно только новый запрос доступа");
        if (rights is { } selected && (!selected.HasFlag(MandateRights.ViewApplications) || (selected & ~Rights) != 0))
            throw new DomainException("Можно подтвердить только запрошенные права, включая просмотр");
        if (days.HasValue && (days < 1 || days > TermDays)) throw new DomainException("Срок превышает запрошенный или меньше дня");
        Rights = rights ?? Rights;
        TermDays = days ?? TermDays;
        Status = MandateStatus.Active;
        ConfirmedAt = now;
        ValidUntil = now.AddDays(TermDays);
        DecidedBy = actor;
        Raise(new MandateChanged(Id, Status, now));
    }

    /// <summary>Клиент отклоняет запрос или отзывает действующий доступ.</summary>
    public void Revoke(string actor, DateTimeOffset now)
    {
        if (StatusAt(now) is not (MandateStatus.Pending or MandateStatus.Active))
            throw new DomainException("Этот доступ уже не действует");
        PendingRenewal = null;
        Status = MandateStatus.Revoked;
        ClosedAt = now;
        DecidedBy = actor;
        Raise(new MandateChanged(Id, Status, now));
    }

    /// <summary>Записать истёкший срок: освобождает место для нового запроса к этому же клиенту.</summary>
    public void Expire(DateTimeOffset now)
    {
        if (StatusAt(now) != MandateStatus.Expired) throw new DomainException("Срок доступа ещё не вышел");
        if (Status == MandateStatus.Expired) return;
        PendingRenewal = null;
        Status = MandateStatus.Expired;
        ClosedAt = ValidUntil;
        Raise(new MandateChanged(Id, Status, now));
    }

    public void ChangeTerms(MandateRights rights, int? days, string actor, DateTimeOffset now)
    {
        Ensure(MandateStatus.Active, now, "Изменить можно только действующий доступ");
        if (!rights.HasFlag(MandateRights.ViewApplications) || (rights & ~MandateRights.All) != 0)
            throw new DomainException("Выберите права агента, включая просмотр");
        if (days is < 1 or > MaxTermDays) throw new DomainException("Срок доступа — от 1 до 365 дней");
        var until = days.HasValue ? now.AddDays(days.Value) : ValidUntil;
        Raise(new MandateTermsChanged(Rights, rights, ValidUntil, until, actor, now));
        Rights = rights;
        ValidUntil = until;
        TermDays = days ?? TermDays;
        DecidedBy = actor;
    }

    private void Ensure(MandateStatus expected, DateTimeOffset now, string error)
    {
        if (StatusAt(now) != expected) throw new DomainException(error);
    }
}
