using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;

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

/// <summary>Кому показывать материал. Пустое поле — без ограничения.</summary>
public sealed record FeedTargeting(
    IReadOnlyList<Industry>? Industries = null,
    IReadOnlyList<string>? Regions = null,
    IReadOnlyList<string>? Forms = null,
    int? MinAgeMonths = null,
    int? MaxAgeMonths = null,
    IReadOnlyList<int>? Months = null,
    ProductCode? ProductHint = null,
    bool BoostOnStruggle = false);

/// <summary>Материал ленты из контент-системы банка: банк включает, выключает и правит его в бэк-офисе.</summary>
public sealed record FeedArticle(string Id, FeedKind Kind, string Title, string Body, string Source, FeedTargeting Targeting, bool Active, int Priority, DateTimeOffset UpdatedAt, string? UpdatedBy);

public sealed record FeedAction(string Label, string To);

/// <summary>Карточка ленты. Why — «почему я это вижу», Weight — вес ранжирования (прозрачный).</summary>
public sealed record FeedItem(string Id, FeedKind Kind, string Title, string Body, string? Source, FeedAction? Action, IReadOnlyList<string> Why, int Weight);

/// <summary>Сигналы, по которым собрана лента, — показываются клиенту плашкой «Лента собрана под вас».</summary>
public sealed record FeedSignals(Industry Industry, string Region, int BusinessAgeMonths, bool CashGap, bool StructuralOutflow, int OpenApplications);

public sealed record FeedResult(IReadOnlyList<FeedItem> Items, FeedSignals Signals);

public enum FeedEventType
{
    Impression,
    Click,
}

public sealed record FeedEvent(string ItemId, FeedKind ItemKind, FeedEventType Type);

/// <summary>Хранилище контента ленты и журнала показов (Postgres).</summary>
public interface IFeedStore
{
    Task<IReadOnlyList<FeedArticle>> ListAsync(bool activeOnly, CancellationToken ct);
    Task<FeedArticle?> FindAsync(string id, CancellationToken ct);
    Task SaveAsync(FeedArticle article, CancellationToken ct);
    Task RecordAsync(string companyInn, IReadOnlyList<FeedEvent> events, DateTimeOffset at, CancellationToken ct);
}

/// <summary>
/// Персональная лента на сервере: карточки-триггеры (радар, статусы заявок) + материалы контент-системы,
/// отобранные по профилю. Ранжирование прозрачное: у каждой карточки есть причины «почему я это вижу».
/// Показы и клики пишутся в журнал — по ним бэк-офис считает конверсию радара и пилотные метрики.
/// </summary>
public sealed class FeedService(
    CompanyInsightsService insights,
    ILoanApplicationRepository applications,
    IFeedStore store,
    TimeProvider clock)
{
    public const int MaxStatusCards = 2;

    public async Task<FeedResult> BuildAsync(string inn, CancellationToken ct)
    {
        var profile = await insights.GetProfileAsync(inn, ct);
        var cashflow = await insights.GetCashflowAsync(inn, ct);
        var apps = await applications.ListByCompanyAsync(profile.Registration.Inn, ct);
        var articles = await store.ListAsync(activeOnly: true, ct);
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var reg = profile.Registration;
        var items = new List<FeedItem>();

        // 1. Радар: только если банк рассчитал предложение (тот же движок, что и заявка)
        var gap = cashflow.Forecast.Gap;
        if (gap is not null && cashflow.Offer is { } radar)
        {
            var causes = string.Join(", ", gap.Causes.Select(c => c.Name.ToLowerInvariant()).Distinct().Take(3));
            var cover = radar.CoversGap ? "закроет разрыв" : "закроет большую часть разрыва";
            items.Add(new FeedItem(
                "radar",
                FeedKind.Radar,
                $"Через {gap.DaysAhead} дн. может не хватить ~{Money(gap.Amount)}",
                $"Первый день в минусе — {gap.Date:dd.MM}, самый глубокий минус — {gap.TroughDate ?? gap.Date:dd.MM}: по графику {causes}. Овердрафт на {Money(radar.Amount)} уже рассчитан для вас и {cover} — проценты только за дни в минусе.",
                null,
                new FeedAction("Оформить овердрафт", $"/app/apply/overdraft?amount={radar.Amount:0}&source=radar"),
                ["Прогноз остатка по вашему счёту на 60 дней", "Регулярные платежи из выписки", $"Сезонность: {IndustryTitle(reg.Industry)}"],
                100));
        }
        else if (gap is not null && cashflow.ActiveOverdraft is { } active)
        {
            items.Add(new FeedItem(
                "radar-covered",
                FeedKind.Insight,
                $"Разрыв {gap.Date:dd.MM} закрыт овердрафтом {active.Number}",
                $"Лимит {Money(active.Amount)} покрывает прогнозный минус {Money(gap.Amount)}. Проценты начислятся только за дни, когда остаток ниже нуля.",
                null,
                null,
                ["Прогноз остатка на 60 дней", "Ваш действующий овердрафт"],
                90));
        }

        // 1б. Структурный отток: овердрафт не поможет — вместо кредита совет
        if (gap is { Structural: true })
            items.Add(new FeedItem(
                "structural-outflow",
                FeedKind.Insight,
                $"Расходы стабильно выше поступлений: к {gap.Date:dd.MM} минус до {Money(gap.Amount)}",
                "Это не временный разрыв, а постоянный отток — овердрафт его не закроет, а только увеличит долг. Посмотрите крупные регулярные платежи и выручку; если нужны деньги на рост выручки, подберите кредит под цель.",
                null,
                new FeedAction("Подобрать решение", "/app/products"),
                ["Прогноз остатка на 60 дней", "Больше 40% дней в минусе или минус к концу горизонта"],
                99));

        // 2. Статусы заявок: больше двух — сворачиваем в одну карточку
        var statusCards = apps.Select(StatusCard).OfType<FeedItem>().ToList();
        if (statusCards.Count > MaxStatusCards)
            items.Add(new FeedItem(
                "status-summary",
                FeedKind.Status,
                $"{statusCards.Count} заявки ждут вашего внимания",
                string.Join(" · ", statusCards.Select(c => c.Title)),
                null,
                new FeedAction("Мои заявки", "/app/applications"),
                ["Ваши активные заявки"],
                statusCards.Max(c => c.Weight)));
        else
            items.AddRange(statusCards);

        // 3. Материалы контент-системы по профилю
        var struggling = apps.Any(a => a.Status is ApplicationStatus.Rejected or ApplicationStatus.CounterOffer or ApplicationStatus.ManualReview && !a.Umbrella);
        foreach (var a in articles)
        {
            var t = a.Targeting;
            var why = new List<string>();
            var weight = 10 + a.Priority;
            if (t.Industries is { Count: > 0 })
            {
                if (!t.Industries.Contains(reg.Industry)) continue;
                why.Add($"Ваша отрасль: {IndustryTitle(reg.Industry)}");
                weight += 25;
            }
            if (t.Regions is { Count: > 0 })
            {
                if (!t.Regions.Contains(reg.Region)) continue;
                why.Add($"Ваш регион: {reg.Region}");
                weight += 20;
            }
            if (t.Forms is { Count: > 0 } && !t.Forms.Contains(reg.Form)) continue;
            if (t.MaxAgeMonths is { } maxAge)
            {
                if (profile.BusinessAgeMonths > maxAge) continue;
                why.Add($"Бизнесу {profile.BusinessAgeMonths} мес.");
                weight += 30;
            }
            if (t.MinAgeMonths is { } minAge && profile.BusinessAgeMonths < minAge) continue;
            if (t.Months is { Count: > 0 })
            {
                if (!t.Months.Contains(today.Month - 1)) continue;
                why.Add("Актуально в этом месяце");
                weight += 15;
            }
            if (t.BoostOnStruggle && struggling)
            {
                why.Add("По вашей заявке есть ограничение — это может помочь");
                weight += 45;
            }
            if (why.Count == 0) why.Add("Полезно всем предпринимателям");
            var action = t.ProductHint is { } hint
                ? new FeedAction("Рассчитать условия", $"/app/simulator?product={hint.ToString().ToLowerInvariant()}")
                : a.Kind == FeedKind.Program ? new FeedAction("Рассчитать в калькуляторе", "/app/simulator") : null;
            items.Add(new FeedItem(a.Id, a.Kind, a.Title, a.Body, a.Source, action, why, weight));
        }

        var signals = new FeedSignals(reg.Industry, reg.Region, profile.BusinessAgeMonths, gap is { Structural: false }, gap is { Structural: true },
            apps.Count(OwnExposures.IsOpen));
        return new FeedResult(items.OrderByDescending(i => i.Weight).ToList(), signals);
    }

    public async Task RecordAsync(string inn, IReadOnlyList<FeedEvent> events, CancellationToken ct)
    {
        if (events.Count == 0) return;
        if (events.Count > 50) throw new DomainException("Слишком много событий в одном запросе");
        await store.RecordAsync(new Inn(inn).Value, events, clock.GetUtcNow(), ct);
    }

    private static FeedItem? StatusCard(LoanApplication app)
    {
        var to = $"/app/applications/{app.Id}";
        var product = ProductCatalog.Get(app.Product).Name;
        var what = $"{product} на {Money(app.Decision?.Offer?.Amount ?? app.Amount)}";
        string[] why = [$"Ваша заявка A-{app.Number}"];
        var id = $"status-{app.Id}";
        if (app.PipelineIssue is not null && app.IsInPipeline)
            return new FeedItem(id, FeedKind.Status, $"{what}: задержка в проверке", "Один из внешних источников отвечает дольше обычного. Ничего делать не нужно — мы продолжаем и сообщим здесь.", null, new FeedAction("Статус", to), why, 85);
        return app.Status switch
        {
            ApplicationStatus.NeedInfo => new FeedItem(id, FeedKind.Status, "Банку нужна выписка по счёту", "Загрузите выписку из другого банка за 6 месяцев в формате 1С или CSV — после этого продолжим рассмотрение.", null, new FeedAction("Загрузить", to), why, 95),
            ApplicationStatus.Approved => new FeedItem(id, FeedKind.Status, $"{what}: одобрено — осталось подписать", "Посмотрите условия и подпишите оферту прямо в кабинете.", null, new FeedAction("Посмотреть условия", to), why, 94),
            ApplicationStatus.CounterOffer => new FeedItem(id, FeedKind.Status, $"{what}: банк предлагает другие условия", "Посмотрите условия и варианты — принять или отказаться можно прямо в кабинете.", null, new FeedAction("Посмотреть условия", to), why, 94),
            ApplicationStatus.Rejected => new FeedItem(id, FeedKind.Status, $"{product}: разобрали, почему сейчас не получилось", "В паспорте решения — причины и конкретный план, что сделать, чтобы получить одобрение.", null, new FeedAction("Открыть паспорт решения", to), why, 80),
            ApplicationStatus.Disbursed => new FeedItem(id, FeedKind.Offer, $"{what}: деньги на счёте", app.Product == ProductCode.Overdraft
                ? "Лимит подключён к счёту: деньги спишутся, когда остаток станет нулевым, и вернутся с поступлений."
                : "График платежей — в карточке кредита. Если поступления снизятся, мы предупредим заранее и предложим варианты.", null, new FeedAction("Открыть", to), why, 60),
            ApplicationStatus.ManualReview => new FeedItem(id, FeedKind.Status, $"{what}: заявку смотрит кредитный аналитик", "Обычно это до 1 рабочего дня. Если понадобятся документы — попросим здесь.", null, new FeedAction("Статус", to), why, 70),
            _ => null,
        };
    }

    public static string IndustryTitle(Industry industry) => industry switch
    {
        Industry.Horeca => "общепит",
        Industry.Logistics => "грузоперевозки",
        Industry.Construction => "строительство",
        Industry.Retail => "розничная торговля",
        _ => "производство",
    };

    private static string Money(decimal value)
    {
        var ru = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
        var abs = Math.Abs(value);
        return abs >= 1_000_000 ? (abs / 1_000_000).ToString("0.##", ru) + " млн ₽" : Math.Round(abs / 1_000).ToString(ru) + " тыс. ₽";
    }
}

/// <summary>Контент-система ленты для бэк-офиса: материалы правит и включает сотрудник банка, без релиза фронта.</summary>
public sealed class FeedContentService(IFeedStore store, TimeProvider clock)
{
    public Task<IReadOnlyList<FeedArticle>> ListAsync(CancellationToken ct) => store.ListAsync(activeOnly: false, ct);

    public async Task<FeedArticle> SaveAsync(FeedArticle article, string editor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(article.Id) || article.Id.Length > 60 || !article.Id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new DomainException("Код материала: латиница, цифры и дефис, до 60 символов");
        if (string.IsNullOrWhiteSpace(article.Title) || article.Title.Length > 200) throw new DomainException("Заголовок — от 1 до 200 символов");
        if (string.IsNullOrWhiteSpace(article.Body) || article.Body.Length > 1000) throw new DomainException("Текст — от 1 до 1000 символов");
        if (article.Kind is FeedKind.Radar or FeedKind.Status) throw new DomainException("Карточки радара и статусов собирает система, их нельзя создать вручную");
        if (article.Priority is < -50 or > 50) throw new DomainException("Приоритет — от −50 до 50");
        var saved = article with { Title = article.Title.Trim(), Body = article.Body.Trim(), Source = (article.Source ?? "").Trim(), UpdatedAt = clock.GetUtcNow(), UpdatedBy = editor };
        await store.SaveAsync(saved, ct);
        return saved;
    }

    public async Task<FeedArticle> SetActiveAsync(string id, bool active, string editor, CancellationToken ct)
    {
        var article = await store.FindAsync(id, ct) ?? throw new NotFoundException($"Материал {id} не найден");
        var saved = article with { Active = active, UpdatedAt = clock.GetUtcNow(), UpdatedBy = editor };
        await store.SaveAsync(saved, ct);
        return saved;
    }
}
