using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Feed;

public enum FeedKind
{
    Radar,
    Status,
    Offer,
    Program,
    News,
    Insight,
}

/// <summary>Кому показывать карточку. Пустое условие — подходит всем. Months — номера месяцев 1..12.</summary>
public sealed record FeedAudience(
    IReadOnlyList<Industry>? Industries = null,
    IReadOnlyList<string>? Regions = null,
    IReadOnlyList<string>? Forms = null,
    int? MinAgeMonths = null,
    int? MaxAgeMonths = null,
    IReadOnlyList<int>? Months = null);

/// <summary>Кнопка карточки: To — путь в кабинете клиента.</summary>
public sealed record FeedAction(string Label, string To);

/// <summary>Сигналы процесса, которые поднимают карточку в ленте.</summary>
public enum FeedSignal
{
    /// <summary>По заявке клиента отказ, контроферта или ручная проверка, поручительства в ней нет, а с ним ставка была бы ниже или сумма больше.</summary>
    LimitedApplication,
}

public sealed record FeedBoost(FeedSignal Signal, int Weight, string Why);

/// <summary>
/// Материал ленты — данные, а не код: исходный набор в seed/feed.json, дальше банк включает, выключает
/// и меняет приоритет в бэк-офисе. Правила отбора одинаковы для всех карточек (<see cref="FeedService"/>).
/// </summary>
public sealed class FeedCard
{
    private FeedCard()
    {
        // для EF Core
        Id = Title = Body = string.Empty;
        Audience = new FeedAudience();
        Boosts = [];
    }

    public FeedCard(string id, FeedKind kind, string title, string body, string? source, int priority, FeedAudience? audience,
        FeedAction? action, IReadOnlyList<FeedBoost>? boosts, DateOnly? startsOn, DateOnly? endsOn)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > MaxIdLength) throw new DomainException("Код карточки — от 1 до 80 символов");
        Id = id;
        Kind = kind;
        Title = title;
        Body = body;
        Source = source;
        Priority = priority;
        Audience = audience ?? new FeedAudience();
        Action = action;
        Boosts = boosts ?? [];
        StartsOn = startsOn;
        EndsOn = endsOn;
        Enabled = true;
    }

    public const int MaxIdLength = 80;
    public const int MaxPriority = 100;

    public string Id { get; private set; }
    public FeedKind Kind { get; private set; }
    public string Title { get; private set; }
    public string Body { get; private set; }
    public string? Source { get; private set; }
    public int Priority { get; private set; }
    public bool Enabled { get; private set; }
    public FeedAudience Audience { get; private set; }
    public FeedAction? Action { get; private set; }
    public IReadOnlyList<FeedBoost> Boosts { get; private set; }
    public DateOnly? StartsOn { get; private set; }
    public DateOnly? EndsOn { get; private set; }
    public DateTimeOffset? UpdatedAt { get; private set; }
    public string? UpdatedBy { get; private set; }

    public bool ActiveOn(DateOnly day) => Enabled && (StartsOn is null || day >= StartsOn) && (EndsOn is null || day <= EndsOn);

    /// <summary>Настройка из бэк-офиса: показывать ли карточку и её базовый приоритет. Кто и когда менял — для аудита.</summary>
    public void Configure(bool enabled, int priority, string actor, DateTimeOffset now)
    {
        if (priority is < 0 or > MaxPriority) throw new DomainException($"Приоритет — от 0 до {MaxPriority}");
        Enabled = enabled;
        Priority = priority;
        UpdatedAt = now;
        UpdatedBy = actor;
    }
}

public enum FeedEventKind
{
    /// <summary>Карточку показали клиенту.</summary>
    Impression,
    /// <summary>Клиент нажал кнопку карточки.</summary>
    Click,
    /// <summary>Клиент скрыл карточку — больше её не показываем.</summary>
    Dismiss,
    /// <summary>Из карточки отправлена заявка (ApplicationId) — связь «карточка → заявка» для воронки.</summary>
    Apply,
    /// <summary>
    /// Карточку радара показали бы, но компания в контрольной группе (<see cref="RadarControlGroup"/>).
    /// Пишет только сервер при сборке ленты, от клиента не принимается.
    /// </summary>
    Holdout,
    /// <summary>
    /// Клиент открыл форму заявки — «начал заявку». CardId — канал: start-radar, start-manual, start-simulator
    /// (<see cref="Metrics.PilotMetricsService.StartCardId"/>). Доходимость «начал → отправил» — в воронке пилота.
    /// </summary>
    Start,
    /// <summary>Совет по траншам появился на экране. CardId — идентификатор показа.</summary>
    TrancheAdviceShown,
}

/// <summary>Событие ленты для метрик пилота. CardId — код материала или системной карточки (radar, status-…).</summary>
public sealed class FeedEvent
{
    private FeedEvent()
    {
        // для EF Core
        CompanyInn = CardId = string.Empty;
    }

    public FeedEvent(string companyInn, string cardId, FeedEventKind kind, Guid? applicationId, DateTimeOffset at)
    {
        CompanyInn = companyInn;
        CardId = cardId;
        Kind = kind;
        ApplicationId = applicationId;
        At = at;
    }

    public long Id { get; private set; }
    public string CompanyInn { get; private set; }
    public string CardId { get; private set; }
    public FeedEventKind Kind { get; private set; }
    public Guid? ApplicationId { get; private set; }
    public DateTimeOffset At { get; private set; }
}

/// <summary>Хранилище ленты: материалы и события. Реализация в Infrastructure (EF Core + Postgres), в тестах — в памяти.</summary>
public interface IFeedRepository
{
    Task<IReadOnlyList<FeedCard>> ListCardsAsync(CancellationToken ct);
    Task<FeedCard?> FindCardAsync(string id, CancellationToken ct);

    /// <summary>Добавляет материалы из seed, которых ещё нет. Настройки банка у существующих не трогает.</summary>
    Task<int> AddMissingCardsAsync(IEnumerable<FeedCard> cards, CancellationToken ct);

    Task<IReadOnlySet<string>> DismissedAsync(string companyInn, CancellationToken ct);
    Task<IReadOnlyList<FeedEvent>> ListEventsAsync(CancellationToken ct);
    void AddEvents(IEnumerable<FeedEvent> events);
    Task SaveChangesAsync(CancellationToken ct);
}
