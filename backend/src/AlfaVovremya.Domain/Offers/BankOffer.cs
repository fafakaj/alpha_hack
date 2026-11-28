using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Domain.Offers;

/// <summary>Повод: почему банк обращается именно сейчас.</summary>
public enum OfferTrigger
{
    /// <summary>Найден кассовый разрыв.</summary>
    CashGap,
    LoanHalfRepaid,
    LoanClosed,
    RevenueGrowth,
    LimitExpiring,

    /// <summary>Прежний отказ снят: клиент выполнил план.</summary>
    RejectionLifted,
    Regular,
}

public enum OfferStatus
{
    New,
    Sent,
    Viewed,
    Applied,
    Disbursed,
    Dismissed,
    Declined,
    Expired,
    Withdrawn,
    RenewalRequested,
}

public enum OfferChannel
{
    Client,
    Agent,
    Campaign,
}

/// <summary>Правила предложений. Всё здесь — ДОПУЩЕНИЯ прототипа (docs/jury-spec.md, J1).</summary>
public static class OfferPolicy
{
    public const int ValidDays = 30, DismissedPauseDays = 60, MaxSentPer30Days = 5, LimitExpiringDays = 60, GapHorizonDays = 30;
    public const decimal RevenueGrowth = 1.15m;

    /// <summary>До этого числа наблюдений в группе эффект не показываем: «данных мало».</summary>
    public const int MinObservations = 30;

    /// <summary>Приоритет = шанс × ценность клиенту × срочность. Доход банка сюда не входит: предлагаем нужное, а не дорогое.</summary>
    public static OfferPriority Priority(OfferTrigger trigger, bool needsAnalyst, int? daysToEvent)
    {
        var chance = needsAnalyst ? 0.6m : 1m;
        var value = trigger switch
        {
            OfferTrigger.CashGap => 1m,
            OfferTrigger.LimitExpiring => 0.9m,
            OfferTrigger.RejectionLifted => 0.8m,
            OfferTrigger.RevenueGrowth or OfferTrigger.LoanClosed => 0.7m,
            OfferTrigger.LoanHalfRepaid => 0.6m,
            _ => 0.4m,
        };
        var urgency = daysToEvent switch { null => 0.5m, <= 7 => 1m, <= 14 => 0.9m, <= 30 => 0.7m, _ => 0.6m };
        return new(chance, value, urgency, Math.Round(chance * value * urgency * 100));
    }

    public static string Text(OfferTrigger trigger) => trigger switch
    {
        OfferTrigger.CashGap => "Скоро может не хватить денег на платежи",
        OfferTrigger.LoanHalfRepaid => "Вы погасили половину кредита",
        OfferTrigger.LoanClosed => "Вы закрыли кредит",
        OfferTrigger.RevenueGrowth => "Выручка выросла",
        OfferTrigger.LimitExpiring => "Срок лимита подходит к концу",
        OfferTrigger.RejectionLifted => "Причина прежнего отказа устранена",
        _ => "По вашим оборотам доступен кредит",
    };
}

public sealed record OfferPriority(decimal Chance, decimal Value, decimal Urgency, decimal Total);

/// <summary>Внутренняя оценка: только для модели и аудита, в ответы клиенту, агенту и менеджеру не попадает.</summary>
public sealed record OfferInternal(double Pd, RiskClass Grade, double Dscr, string? Industry = null, Guid? RenewalLoanId = null, Guid? RenewalRequestId = null);

/// <summary>Условия предложения, посчитанные тем же движком, что и заявка.</summary>
public sealed record OfferTerms(ProductCode Product, decimal Amount, int TermMonths, decimal Rate, decimal MonthlyPayment, bool Collateral, Pledge? Pledge);

/// <summary>Предложение банка клиенту (J1). Переходы — таблица; одно открытое на компанию и продукт (и в БД).</summary>
public sealed class BankOffer
{
    private static readonly IReadOnlyDictionary<OfferStatus, OfferStatus[]> Allowed = new Dictionary<OfferStatus, OfferStatus[]>
    {
        [OfferStatus.New] = [OfferStatus.Sent, OfferStatus.Expired, OfferStatus.Withdrawn],
        [OfferStatus.Sent] = [OfferStatus.Viewed, OfferStatus.Applied, OfferStatus.RenewalRequested, OfferStatus.Dismissed, OfferStatus.Expired, OfferStatus.Withdrawn],
        [OfferStatus.Viewed] = [OfferStatus.Applied, OfferStatus.RenewalRequested, OfferStatus.Dismissed, OfferStatus.Expired, OfferStatus.Withdrawn],
        [OfferStatus.Applied] = [OfferStatus.Disbursed, OfferStatus.Declined],
    };

    private BankOffer() => (CompanyInn, Reasons, PolicyVersion, ModelVersion, Internal) = ("", [], "", "", null!); // для EF Core

    public BankOffer(string companyInn, OfferTerms terms, OfferTrigger trigger, IReadOnlyList<string> reasons, OfferPriority priority, bool needsAnalyst, bool withBureau, bool control,
        string policyVersion, string modelVersion, OfferInternal assessment, DateTimeOffset now, DateOnly? eventOn = null)
    {
        Id = Guid.CreateVersion7(now);
        (CompanyInn, Product, Amount, TermMonths, Rate, MonthlyPayment) = (companyInn, terms.Product, terms.Amount, terms.TermMonths, terms.Rate, terms.MonthlyPayment);
        (Collateral, CollateralType, CollateralValue) = (terms.Collateral, terms.Pledge?.Type, terms.Pledge?.Value);
        (Trigger, Reasons, Priority, NeedsAnalyst, WithBureau, Control) = (trigger, reasons, priority.Total, needsAnalyst, withBureau, control);
        (PolicyVersion, ModelVersion, Internal, CreatedAt, EventOn) = (policyVersion, modelVersion, assessment, now, eventOn);
        ValidUntil = now.AddDays(OfferPolicy.ValidDays);
    }

    public Guid Id { get; private set; }
    public string CompanyInn { get; private set; }
    public ProductCode Product { get; private set; }
    public decimal Amount { get; private set; }
    public int TermMonths { get; private set; }
    public decimal Rate { get; private set; }
    public decimal MonthlyPayment { get; private set; }
    public bool Collateral { get; private set; }
    public CollateralType? CollateralType { get; private set; }
    public decimal? CollateralValue { get; private set; }
    public OfferTrigger Trigger { get; private set; }
    public IReadOnlyList<string> Reasons { get; private set; }
    public decimal Priority { get; private set; }

    /// <summary>Сумму или условия решит аналитик: движок один не одобрит.</summary>
    public bool NeedsAnalyst { get; private set; }

    /// <summary>Посчитано с мягким запросом в БКИ (есть согласие); без него — по данным банка.</summary>
    public bool WithBureau { get; private set; }

    /// <summary>Контрольная группа: посчитано, но никому не показано.</summary>
    public bool Control { get; private set; }
    public OfferStatus Status { get; private set; } = OfferStatus.New;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ValidUntil { get; private set; }

    /// <summary>Дата события, к которому относится предложение (разрыв, конец лимита).</summary>
    public DateOnly? EventOn { get; private set; }
    public OfferChannel? Channel { get; private set; }
    public string? AgentId { get; private set; }
    public string? SentBy { get; private set; }
    public DateTimeOffset? SentAt { get; private set; }
    public DateTimeOffset? ViewedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>Менеджер отложил до этого момента.</summary>
    public DateTimeOffset? PostponedUntil { get; private set; }
    public string? DismissReason { get; private set; }
    public Guid? ApplicationId { get; private set; }
    public Guid? CampaignId { get; private set; }
    public string PolicyVersion { get; private set; }
    public string ModelVersion { get; private set; }
    public OfferInternal Internal { get; private set; }
    public string? Industry => Internal.Industry;
    public Guid? RenewalLoanId => Internal.RenewalLoanId;
    public Guid? RenewalRequestId => Internal.RenewalRequestId;
    public uint Version { get; private set; }

    public bool IsOpen => Status is OfferStatus.New or OfferStatus.Sent or OfferStatus.Viewed;

    public bool AssignedTo(string agentId, string inn, DateTimeOffset now) =>
        !Control && Channel == OfferChannel.Agent && AgentId == agentId && CompanyInn == inn &&
        Status is (OfferStatus.Sent or OfferStatus.Viewed) && ValidUntil > now;

    /// <summary>Клиент видит отправленное ему, пока действует. Переданное агенту клиенту покажет агент.</summary>
    public bool VisibleToClient(DateTimeOffset now) => !Control && Channel is OfferChannel.Client or OfferChannel.Campaign && Status is OfferStatus.Sent or OfferStatus.Viewed && ValidUntil > now;

    public void Send(OfferChannel channel, string by, DateTimeOffset now, string? agentId = null, Guid? campaignId = null)
    {
        if (Control) throw new DomainException("Клиент в контрольной группе: предложение не показываем");
        if (ValidUntil <= now) throw new DomainException("Срок предложения прошёл — пересчитайте");
        MoveTo(OfferStatus.Sent, now);
        (Channel, SentBy, SentAt, AgentId, CampaignId, PostponedUntil) = (channel, by, now, agentId, campaignId, null);
    }

    public void View(DateTimeOffset now)
    {
        if (Status != OfferStatus.Sent) return; // повторный просмотр ничего не меняет
        MoveTo(OfferStatus.Viewed, now);
        ViewedAt = now;
    }

    public void Dismiss(string? reason, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 200) throw new DomainException("Выберите причину — до 200 символов");
        MoveTo(OfferStatus.Dismissed, now);
        DismissReason = reason.Trim();
    }

    public void Withdraw(DateTimeOffset now) => MoveTo(OfferStatus.Withdrawn, now);

    public void Postpone(DateTimeOffset until, DateTimeOffset now)
    {
        if (Status != OfferStatus.New) throw new DomainException("Отложить можно только неотправленное");
        if (until <= now || until > ValidUntil) throw new DomainException("Отложить можно до конца срока предложения");
        PostponedUntil = until;
    }

    public void MarkRenewalRequested(Guid requestId, DateTimeOffset now)
    {
        if (RenewalLoanId is null || Control || Channel == OfferChannel.Agent || ValidUntil <= now)
            throw new DomainException("Предложение продления недоступно");
        MoveTo(OfferStatus.RenewalRequested, now);
        Internal = Internal with { RenewalRequestId = requestId };
    }

    public void Apply(Guid applicationId, DateTimeOffset now)
    {
        if (RenewalLoanId is not null) throw new DomainException("Продление оформляется в действующем договоре");
        if (ValidUntil <= now) throw new DomainException("Срок предложения прошёл: подайте обычную заявку, условия посчитаем заново");
        MoveTo(OfferStatus.Applied, now);
        ApplicationId = applicationId;
    }

    /// <summary>Чем закончилась заявка по предложению. Не «оформлено» — состояние не меняем.</summary>
    public void Finish(bool disbursed, DateTimeOffset now)
    {
        if (Status == OfferStatus.Applied) MoveTo(disbursed ? OfferStatus.Disbursed : OfferStatus.Declined, now);
    }

    /// <returns>true — срок вышел, предложение закрыто.</returns>
    public bool ExpireIfDue(DateTimeOffset now)
    {
        if (!IsOpen || ValidUntil > now) return false;
        MoveTo(OfferStatus.Expired, now);
        return true;
    }

    private void MoveTo(OfferStatus to, DateTimeOffset now)
    {
        if (!Allowed.TryGetValue(Status, out var next) || !next.Contains(to)) throw new DomainException($"Предложение: переход {Status} → {to} не разрешён");
        Status = to;
        if (!IsOpen) ClosedAt = now;
    }
}

/// <summary>Что клиент разрешил: получать предложения и мягкий запрос в БКИ. Записи нет — предложения разрешены, БКИ — нет.</summary>
public sealed class OfferPreference
{
    private OfferPreference() => CompanyInn = ""; // для EF Core

    public OfferPreference(string inn) => CompanyInn = inn;

    public string CompanyInn { get; private set; }
    public bool Enabled { get; private set; } = true;
    public bool SoftBureau { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public void Set(bool enabled, bool softBureau, DateTimeOffset now) => (Enabled, SoftBureau, UpdatedAt) = (enabled, softBureau, now);
}

public enum CampaignStatus
{
    Draft,
    Running,
    Stopped,
}

/// <summary>Кампания: сегмент по продукту и поводу. Частотные ограничения действуют и на неё.</summary>
public sealed class OfferCampaign
{
    private OfferCampaign() => (Name, CreatedBy) = ("", ""); // для EF Core

    public OfferCampaign(string name, ProductCode? product, OfferTrigger? trigger, decimal minPriority, string createdBy, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100) throw new DomainException("Название кампании — до 100 символов");
        if (minPriority is < 0 or > 100) throw new DomainException("Приоритет — от 0 до 100");
        Id = Guid.CreateVersion7(now);
        (Name, Product, Trigger, MinPriority, CreatedBy, CreatedAt) = (name.Trim(), product, trigger, minPriority, createdBy, now);
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; }
    public ProductCode? Product { get; private set; }
    public OfferTrigger? Trigger { get; private set; }
    public decimal MinPriority { get; private set; }
    public CampaignStatus Status { get; private set; } = CampaignStatus.Draft;
    public string CreatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? LaunchedAt { get; private set; }
    public DateTimeOffset? StoppedAt { get; private set; }
    public int Sent { get; private set; }

    public bool Matches(BankOffer o) => (Product is null || o.Product == Product) && (Trigger is null || o.Trigger == Trigger) && o.Priority >= MinPriority;

    public void Launch(int sent, DateTimeOffset now)
    {
        if (Status != CampaignStatus.Draft) throw new DomainException("Запустить можно только черновик");
        (Status, LaunchedAt, Sent) = (CampaignStatus.Running, now, sent);
    }

    public void Stop(DateTimeOffset now)
    {
        if (Status != CampaignStatus.Running) throw new DomainException("Кампания не запущена");
        (Status, StoppedAt) = (CampaignStatus.Stopped, now);
    }
}
