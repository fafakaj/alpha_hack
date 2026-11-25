using System.Globalization;
using System.Text.RegularExpressions;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Metrics;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Application.Feed;

/// <summary>Карточка ленты для клиента. Why — «почему я это вижу», Weight — итоговый вес ранжирования.</summary>
public sealed record FeedItem(string Id, FeedKind Kind, string Title, string Body, string? Source, FeedAction? Action, IReadOnlyList<string> Why, int Weight);

/// <summary>Лента: сигналы профиля («собрана под вас») и карточки по убыванию веса. Notice — пометка, почему нет карточки радара.</summary>
public sealed record FeedView(IReadOnlyList<string> Signals, IReadOnlyList<FeedItem> Items, string? Notice = null);

public sealed record FeedEventInput(string CardId, FeedEventKind Kind, Guid? ApplicationId);

/// <summary>
/// Персональная лента. Системные карточки (радар, структурный отток, статусы заявок) строятся по данным конвейера;
/// материалы берутся из хранилища и отбираются по профилю. Ранжирование прозрачное: у каждой карточки есть причины показа.
/// </summary>
public sealed partial class FeedService(
    CompanyInsightsService insights,
    ILoanApplicationRepository applications,
    IFeedRepository feed,
    TimeProvider clock,
    RadarControlGroup? control = null)
{
    public const string RadarCardId = "radar";
    public const string StructuralCardId = "structural-outflow";
    public const string StatusSummaryCardId = "status-summary";
    public const int MaxEventsPerRequest = 50;

    // Бонусы веса за совпадение с профилем: отрасль и возраст бизнеса важнее региона и сезона
    private const int IndustryBonus = 25;
    private const int RegionBonus = 20;
    private const int AgeBonus = 30;
    private const int SeasonBonus = 15;

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static readonly IReadOnlyDictionary<Industry, string> IndustryLabel = new Dictionary<Industry, string>
    {
        [Industry.Horeca] = "Общепит",
        [Industry.Logistics] = "Логистика",
        [Industry.Construction] = "Строительство",
        [Industry.Retail] = "Розничная торговля",
        [Industry.Manufacturing] = "Производство",
    };

    public async Task<FeedView> BuildAsync(string inn, CancellationToken ct)
    {
        var profile = await insights.GetProfileAsync(inn, ct);
        var company = profile.Registration;
        var cashflow = await insights.GetCashflowAsync(company.Inn, ct);
        var mine = (await applications.ListByCompanyAsync(company.Inn, ct)).Where(a => a.VisibleToClient).ToList();
        var dismissed = await feed.DismissedAsync(company.Inn, ct);
        var today = Today();
        var gap = cashflow.Forecast.Gap;
        var items = new List<FeedItem>();

        // 1. Радар кассового разрыва: сумму считает тот же движок, что решает заявку. Второй овердрафт не предлагаем
        var openOverdraft = mine.Any(a => a.Product == ProductCode.Overdraft && OwnExposures.IsOpen(a));
        // Контрольная группа: карточку не показываем, но отмечаем, что показали бы, — база для дополнительности в метриках
        var holdout = control?.IsHoldout(company.Inn) == true;
        if (holdout && gap is not null && cashflow.Offer is not null && !openOverdraft)
        {
            feed.AddEvents([new FeedEvent(company.Inn, RadarCardId, FeedEventKind.Holdout, null, clock.GetUtcNow())]);
            await feed.SaveChangesAsync(ct);
        }
        else if (gap is not null && cashflow.Offer is { } offer && !openOverdraft)
        {
            var causes = string.Join(", ", gap.Causes.Select(c => c.NameInSentence()).Distinct().Take(3));
            var cover = offer.CoversGap ? "закроет разрыв" : "закроет большую часть разрыва";
            items.Add(new FeedItem(
                RadarCardId,
                FeedKind.Radar,
                $"Через {gap.DaysAhead} дн. может не хватить ~{RubShort(gap.Amount)}",
                $"{DayMonth(gap.Date)} по графику: {causes}. Поступлений к этой дате по прогнозу не хватит. Овердрафт на {RubShort(offer.Amount)} уже рассчитан для вас и {cover} — проценты только за дни в минусе, плата за лимит — 1% в год.",
                null,
                new FeedAction("Оформить овердрафт", $"/app/apply/overdraft?amount={offer.Amount:0}&source=radar&card={RadarCardId}"),
                ["Прогноз остатка по вашему счёту на 60 дней", "Регулярные платежи из выписки", $"Сезонность: {IndustryLabel[company.Industry].ToLower(Ru)}"],
                100));
        }

        // 1б. Структурный отток: овердрафт не поможет, поэтому вместо кредита — совет
        if (gap is { Structural: true })
        {
            items.Add(new FeedItem(
                StructuralCardId,
                FeedKind.Insight,
                $"Расходы стабильно выше поступлений: к {DayMonth(gap.Date)} минус до {RubShort(gap.Amount)}",
                "Это не временный разрыв, а постоянный отток — овердрафт его не закроет, а только увеличит долг. Посмотрите крупные регулярные платежи и выручку; если нужны деньги на рост выручки, подберите кредит под цель.",
                null,
                new FeedAction("Подобрать решение", "/app/products"),
                ["Прогноз остатка на 60 дней", "Больше 40% дней в минусе или минус к концу горизонта"],
                99));
        }

        // 2. Карточки по статусам заявок — лента реагирует на процесс. Больше двух сворачиваем в одну
        var statusCards = mine.Select(StatusCard).OfType<FeedItem>().ToList();
        if (statusCards.Count > 2)
            items.Add(new FeedItem(
                StatusSummaryCardId,
                FeedKind.Status,
                $"{statusCards.Count} заявки ждут вашего внимания",
                string.Join(" · ", statusCards.Select(c => c.Title)),
                null,
                new FeedAction("Мои заявки", "/app/applications"),
                ["Ваши активные заявки"],
                statusCards.Max(c => c.Weight)));
        else
            items.AddRange(statusCards);

        // 3. Материалы банка, отобранные по профилю
        // «Поручительство может помочь» — только если движок посчитал, что с ним ставка ниже или сумма больше
        var limited = mine.Any(a => a.Status is (ApplicationStatus.Rejected or ApplicationStatus.CounterOffer or ApplicationStatus.ManualReview)
            && !a.Umbrella && a.Decision is { UmbrellaHelps: true });
        foreach (var card in await feed.ListCardsAsync(ct))
        {
            if (!card.ActiveOn(today)) continue;
            if (Match(card, company, profile.BusinessAgeMonths, today, limited) is { } item) items.Add(item);
        }

        var signals = new List<string>
        {
            IndustryLabel[company.Industry].ToLower(Ru),
            company.Region,
            $"{profile.BusinessAgeMonths} мес. бизнесу",
            gap is null ? "без разрывов" : cashflow.ActiveOverdraft is not null ? $"разрыв {DayMonth(gap.Date)} закрыт овердрафтом" : $"разрыв {DayMonth(gap.Date)}",
            mine.Count > 0 ? $"заявок: {mine.Count}" : "заявок нет",
        };
        var visible = items
            .Where(i => !dismissed.Contains(i.Id))
            .OrderByDescending(i => i.Weight)
            .ThenBy(i => i.Id, StringComparer.Ordinal)
            .ToList();
        return new FeedView(signals, visible, openOverdraft || holdout ? null : cashflow.RadarNotice);
    }

    /// <summary>Подходит ли материал клиенту, с каким весом и почему. null — не показывать.</summary>
    public static FeedItem? Match(FeedCard card, CompanyRegistration company, int businessAgeMonths, DateOnly today, bool limitedApplication)
    {
        var a = card.Audience;
        var why = new List<string>();
        var weight = card.Priority;
        if (a.Industries is { Count: > 0 })
        {
            if (!a.Industries.Contains(company.Industry)) return null;
            why.Add($"Ваша отрасль: {IndustryLabel[company.Industry].ToLower(Ru)}");
            weight += IndustryBonus;
        }
        if (a.Regions is { Count: > 0 })
        {
            if (!a.Regions.Contains(company.Region)) return null;
            why.Add($"Ваш регион: {company.Region}");
            weight += RegionBonus;
        }
        if (a.Forms is { Count: > 0 } && !a.Forms.Contains(company.Form)) return null;
        if (a.MinAgeMonths is { } min && businessAgeMonths < min) return null;
        if (a.MaxAgeMonths is { } max)
        {
            if (businessAgeMonths > max) return null;
            why.Add($"Бизнесу {businessAgeMonths} мес.");
            weight += AgeBonus;
        }
        if (a.Months is { Count: > 0 })
        {
            if (!a.Months.Contains(today.Month)) return null;
            why.Add("Актуально в этом месяце");
            weight += SeasonBonus;
        }
        foreach (var boost in card.Boosts)
        {
            if (boost.Signal == FeedSignal.LimitedApplication && limitedApplication)
            {
                why.Add(boost.Why);
                weight += boost.Weight;
            }
        }
        if (why.Count == 0) why.Add("Полезно всем предпринимателям");
        return new FeedItem(card.Id, card.Kind, card.Title, card.Body, card.Source, card.Action, why, weight);
    }

    private static FeedItem? StatusCard(LoanApplication app)
    {
        var to = $"/app/applications/{app.Id}";
        var name = ProductCatalog.Get(app.Product).Name;
        // Название продукта и сумма в заголовке: при нескольких заявках карточки не сливаются в одинаковые
        var what = $"{name} на {RubShort(app.Decision?.Offer?.Amount ?? app.Amount)}";
        var id = $"status-{app.Id}";
        IReadOnlyList<string> why = [$"Ваша заявка A-{app.Number}"];
        return app.Status switch
        {
            ApplicationStatus.AwaitingClient => new FeedItem(id, FeedKind.Status, $"{what}: агент подготовил заявку",
                $"{app.AgentName} ({app.AgentOrganization}) просит проверить условия. В банк заявка уйдёт только после вашего подтверждения.", null, new FeedAction("Проверить", to), why, 96),
            // Тот же текст, что в карточке заявки: что именно просит аналитик
            ApplicationStatus.NeedInfo when app.InfoRequest is { ByAnalyst: true } asked => new FeedItem(id, FeedKind.Status, "Аналитик просит документы",
                $"{asked.What.TrimEnd('.')}. Загрузите в заявке «{what}» — PDF, JPG или PNG.", null, new FeedAction("Загрузить", to), why, 95),
            ApplicationStatus.NeedInfo => new FeedItem(id, FeedKind.Status, "Банку нужна выписка по счёту",
                "Загрузите выписку из другого банка за 6 месяцев — после этого продолжим рассмотрение.", null, new FeedAction("Загрузить", to), why, 95),
            // График платежей появляется после выдачи — до неё говорим про условия оферты
            ApplicationStatus.Approved => new FeedItem(id, FeedKind.Status, $"{what}: одобрено — осталось подписать",
                "Посмотрите условия и подпишите оферту прямо в кабинете.", null, new FeedAction("Посмотреть условия", to), why, 94),
            ApplicationStatus.CounterOffer => new FeedItem(id, FeedKind.Status, $"{what}: банк предлагает другие условия",
                "Посмотрите условия и подпишите оферту прямо в кабинете.", null, new FeedAction("Посмотреть условия", to), why, 94),
            ApplicationStatus.Rejected => new FeedItem(id, FeedKind.Status, $"{name}: разобрали, почему сейчас не получилось",
                "В паспорте решения — причины и конкретный план, что сделать, чтобы получить одобрение.", null, new FeedAction("Открыть паспорт решения", to), why, 80),
            // У овердрафта графика нет: долг гасится поступлениями
            ApplicationStatus.Disbursed when app.Product == ProductCode.Overdraft => new FeedItem(id, FeedKind.Offer, $"{what}: лимит подключён",
                "Когда на счёте не хватит денег на платёж, банк доплатит из лимита, долг погасится с ближайших поступлений.", null, new FeedAction("Подробнее", "/app/loans"), why, 60),
            ApplicationStatus.Disbursed => new FeedItem(id, FeedKind.Offer, $"{what}: деньги на счёте",
                "График и платежи — в карточке кредита.", null, new FeedAction("График платежей", "/app/loans"), why, 60),
            ApplicationStatus.ManualReview => new FeedItem(id, FeedKind.Status, $"{what}: заявку смотрит кредитный аналитик",
                $"Обычно это {ProductCatalog.Get(app.Product).ReviewTime}. Если понадобятся документы — попросим здесь.", null, new FeedAction("Статус", to), why, 70),
            _ => null,
        };
    }

    /// <summary>События ленты: показ, клик, скрытие, заявка из карточки, начало заявки. Заявка должна принадлежать той же компании.</summary>
    public async Task RecordAsync(string inn, IReadOnlyList<FeedEventInput> events, CancellationToken ct)
    {
        var companyInn = new Inn(inn).Value;
        if (events.Count is 0 or > MaxEventsPerRequest)
            throw new DomainException($"Передайте от 1 до {MaxEventsPerRequest} событий");
        var now = clock.GetUtcNow();
        var accepted = new List<FeedEvent>();
        foreach (var e in events)
        {
            if (string.IsNullOrEmpty(e.CardId) || e.CardId.Length > FeedCard.MaxIdLength || !CardIdPattern().IsMatch(e.CardId))
                throw new DomainException("Код карточки: латиница, цифры и дефис, до 80 символов");
            if (e.Kind == FeedEventKind.TrancheAdviceShown) throw new DomainException("Показ совета регистрируется на экране траншей");
            if (e.Kind == FeedEventKind.Holdout)
                throw new DomainException("Контрольную группу отмечает сервер: событие HOLDOUT от клиента не принимается");
            if (e.Kind == FeedEventKind.Start && !PilotMetricsService.StartCardIds.Contains(e.CardId))
                throw new DomainException("Для события START код — канал заявки: start-radar, start-manual, start-simulator или start-bankoffer");
            // Метрики пилота не накручиваются выдуманными карточками: только карточки каталога и системные карточки ленты
            if (e.Kind != FeedEventKind.Start && !await KnownCardAsync(e.CardId, ct))
                throw new NotFoundException($"Карточка «{e.CardId}» не найдена в ленте");
            if (e.Kind == FeedEventKind.Apply)
            {
                if (e.ApplicationId is not { } id) throw new DomainException("Для события APPLY нужен applicationId");
                var application = await applications.FindAsync(id, ct);
                if (application is null || application.CompanyInn != companyInn) throw new NotFoundException("Заявка не найдена");
            }
            accepted.Add(new FeedEvent(companyInn, e.CardId, e.Kind, e.Kind == FeedEventKind.Apply ? e.ApplicationId : null, now));
        }
        feed.AddEvents(accepted);
        await feed.SaveChangesAsync(ct);
    }

    public async Task RecordTrancheImpressionAsync(string inn, Guid impressionId, CancellationToken ct)
    {
        if (impressionId == Guid.Empty) throw new DomainException("Укажите идентификатор показа совета");
        feed.AddEvents([new FeedEvent(new Inn(inn).Value, impressionId.ToString("N"), FeedEventKind.TrancheAdviceShown, null, clock.GetUtcNow())]);
        await feed.SaveChangesAsync(ct);
    }

    public Task<IReadOnlyList<FeedCard>> ListCardsAsync(CancellationToken ct) => feed.ListCardsAsync(ct);

    private async Task<bool> KnownCardAsync(string cardId, CancellationToken ct) =>
        cardId is RadarCardId or StructuralCardId or StatusSummaryCardId
        || cardId.StartsWith("status-", StringComparison.Ordinal)
        || (await feed.ListCardsAsync(ct)).Any(c => c.Id == cardId);

    public async Task<FeedCard> ConfigureCardAsync(string id, bool enabled, int priority, string actor, CancellationToken ct)
    {
        var card = await feed.FindCardAsync(id, ct) ?? throw new NotFoundException($"Карточка {id} не найдена");
        card.Configure(enabled, priority, actor, clock.GetUtcNow());
        await feed.SaveChangesAsync(ct);
        return card;
    }

    /// <summary>«3 ноября» — как formatDate на фронте.</summary>
    public static string DayMonth(DateOnly date) => date.ToString("d MMMM", Ru);

    /// <summary>«353 тыс. ₽», «1,25 млн ₽» — как formatRubShort на фронте.</summary>
    public static string RubShort(decimal value)
    {
        var abs = Math.Abs(value);
        var sign = value < 0 ? "−" : "";
        if (abs >= 1_000_000)
        {
            var millions = abs / 1_000_000;
            return sign + millions.ToString(millions >= 10 ? "0.#" : "0.##", Ru) + " млн ₽";
        }
        if (abs >= 1_000) return sign + Math.Round(abs / 1_000, MidpointRounding.AwayFromZero).ToString("0", Ru) + " тыс. ₽";
        return sign + Math.Round(abs, MidpointRounding.AwayFromZero).ToString("0", Ru) + " ₽";
    }

    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex CardIdPattern();

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
}
