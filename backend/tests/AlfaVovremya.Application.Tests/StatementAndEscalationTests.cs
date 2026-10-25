using System.Text;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Backoffice;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Feed;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlfaVovremya.Application.Tests;

public class StatementParserTests
{
    private readonly StatementParser _parser = new();
    private static readonly DateOnly To = new(2026, 10, 19);

    [Fact]
    public void One_c_statement_becomes_turnover_profile_with_recurring_payments()
    {
        var persona = SeedPersonas.Get("retail");
        var parsed = _parser.Parse(StatementSamples.OneC(persona, To), persona.Inn);

        Assert.Equal("1С", parsed.Format);
        Assert.Equal(6, parsed.Profile.StatementMonths);
        Assert.Equal(AccountDataSource.Statement, parsed.Profile.Source);
        Assert.True(parsed.Profile.HasStatements);
        // Средние поступления в день — как в профиле счёта (± сезонность)
        var days = Enumerable.Range(0, To.DayNumber - parsed.From.DayNumber + 1).Select(i => parsed.From.AddDays(i)).ToList();
        var expected = days.Average(d => persona.Account.AvgDailyIncome * persona.Account.Seasonality[d.Month - 1]);
        Assert.InRange(parsed.Profile.AvgDailyIncome, expected * 0.98m, expected * 1.02m);
        // Регулярные платежи найдены по контрагенту
        Assert.Contains(parsed.Profile.Recurring, r => persona.Account.Recurring.Any(p => p.Name == r.Name));
    }

    [Fact]
    public void Statement_of_another_company_is_rejected()
    {
        var persona = SeedPersonas.Get("retail");
        var foreign = StatementSamples.OneC(persona, To, ownerInn: SeedPersonas.Get("coffee").Inn);
        Assert.Throws<DomainException>(() => _parser.Parse(foreign, persona.Inn));
    }

    [Fact]
    public void Too_short_or_empty_statement_is_rejected()
    {
        var persona = SeedPersonas.Get("retail");
        Assert.Throws<DomainException>(() => _parser.Parse(StatementSamples.OneC(persona, To, months: 1), persona.Inn));
        Assert.Throws<DomainException>(() => _parser.Parse("hello"u8.ToArray(), persona.Inn));
    }

    [Fact]
    public void Csv_statement_is_supported()
    {
        var sb = new StringBuilder("дата;сумма;контрагент;назначение\n");
        for (var d = new DateOnly(2026, 5, 1); d <= To; d = d.AddDays(1))
        {
            sb.Append($"{d:dd.MM.yyyy};50000,00;Покупатели;Выручка\n");
            if (d.Day == 5) sb.Append($"{d:dd.MM.yyyy};-300000,00;ООО Аренда;Аренда\n");
        }
        var parsed = _parser.Parse(Encoding.UTF8.GetBytes(sb.ToString()), "667013186014");
        Assert.Equal("CSV", parsed.Format);
        Assert.Contains(parsed.Profile.Recurring, r => r.Amount == 300_000 && r.DayOfMonth == 5);
    }

    [Fact]
    public async Task Text_file_that_is_not_a_statement_cannot_pass_as_statement()
    {
        var clock = new FixedTimeProvider();
        var repository = new InMemoryApplicationRepository();
        var service = new LoanApplicationService(repository, new FakeBorrowerGateway(clock), new DocumentPolicy(), new StatementParser(), new InMemoryDocumentStore(), clock);
        var app = LoanApplication.Submit(new Inn("667013186014"), ProductCode.Express, 1_000_000, 24, "Закупка", false, false, new ConsentSet(true, true, true), ApplicationSource.Manual, "Клиент", null, clock.GetUtcNow());
        repository.Add(app);
        app.StartValidation(clock.GetUtcNow());
        app.CompleteValidation(false, clock.GetUtcNow());

        // 5-байтовый hello.txt больше не проводит заявку дальше
        await Assert.ThrowsAsync<DomainException>(() =>
            service.UploadDocumentAsync(app.Id, new UploadedFile("hello.txt", "text/plain", "hello"u8.ToArray(), DocumentKind.BankStatement), "Клиент", CancellationToken.None));
        Assert.Equal(ApplicationStatus.NeedInfo, app.Status);
    }
}

public class EscalationAndFeedTests
{
    private readonly FixedTimeProvider _clock = new();
    private readonly InMemoryApplicationRepository _repository = new();
    private readonly FakeBorrowerGateway _gateway;
    private readonly LoanApplicationService _service;
    private readonly PipelineProcessor _pipeline;

    public EscalationAndFeedTests()
    {
        _gateway = new FakeBorrowerGateway(_clock);
        _service = new LoanApplicationService(_repository, _gateway, new DocumentPolicy(), new StatementParser(), new InMemoryDocumentStore(), _clock);
        _pipeline = new PipelineProcessor(_repository, _gateway, new DecisionEngine(), _clock, NullLogger<PipelineProcessor>.Instance);
    }

    private Task<LoanApplication> SubmitAsync(string persona, ProductCode product, decimal amount, int term, ApplicationSource source = ApplicationSource.Manual) =>
        _service.SubmitAsync(SeedPersonas.Get(persona).Inn,
            new SubmitApplicationCommand(product, amount, term, "Тест", false, false, new ConsentSet(true, true, true), source),
            "Клиент", null, CancellationToken.None);

    [Fact]
    public async Task Long_outage_escalates_and_analyst_can_restart_step()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        _gateway.BureauDown = true;
        for (var i = 0; i < 12; i++) await _pipeline.AdvanceAsync(app.Id, CancellationToken.None);
        Assert.Equal(ApplicationStatus.Enrichment, app.Status);
        Assert.NotNull(app.PipelineIssue);
        Assert.Contains(app.History, h => h.Note?.StartsWith("Эскалация") == true);

        _gateway.BureauDown = false;
        await _service.RestartPipelineAsync(app.Id, "Андеррайтер", CancellationToken.None);
        while (await _pipeline.AdvanceAsync(app.Id, CancellationToken.None) == StepResult.Advanced) { }
        Assert.Equal(ApplicationStatus.Approved, app.Status);
        Assert.Null(app.PipelineIssue);
    }

    [Fact]
    public void Dead_letter_marks_application_for_analyst()
    {
        var app = LoanApplication.Submit(new Inn("165552601875"), ProductCode.Overdraft, 450_000, 12, "Разрыв", false, false, new ConsentSet(true, true, true), ApplicationSource.Manual, "Анна", null, _clock.GetUtcNow());
        app.MarkPipelineFailure("timeout", _clock.GetUtcNow());
        Assert.Equal("timeout", app.PipelineIssue);
        Assert.Contains(app.History, h => h.Note?.Contains("дежурный аналитик") == true);
    }

    private sealed class MemoryFeedStore : IFeedStore, IFeedAnalytics
    {
        public List<FeedArticle> Articles { get; } =
        [
            new("n-horeca", FeedKind.Insight, "Кофейням", "Текст", "Источник", new FeedTargeting(Industries: [Industry.Horeca]), true, 0, default, null),
            new("n-logistics", FeedKind.News, "Перевозчикам", "Текст", "Источник", new FeedTargeting(Industries: [Industry.Logistics]), true, 0, default, null),
            new("n-off", FeedKind.News, "Выключено", "Текст", "Источник", new FeedTargeting(), false, 0, default, null),
        ];

        public List<(string Inn, FeedEvent Event)> Events { get; } = [];

        public Task<IReadOnlyList<FeedArticle>> ListAsync(bool activeOnly, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FeedArticle>>(Articles.Where(a => !activeOnly || a.Active).ToList());

        public Task<FeedArticle?> FindAsync(string id, CancellationToken ct) => Task.FromResult(Articles.FirstOrDefault(a => a.Id == id));

        public Task SaveAsync(FeedArticle article, CancellationToken ct)
        {
            Articles.RemoveAll(a => a.Id == article.Id);
            Articles.Add(article);
            return Task.CompletedTask;
        }

        public Task RecordAsync(string companyInn, IReadOnlyList<FeedEvent> events, DateTimeOffset at, CancellationToken ct)
        {
            Events.AddRange(events.Select(e => (companyInn, e)));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<FeedEventCount>> CountsAsync(DateTimeOffset since, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FeedEventCount>>(Events
                .GroupBy(e => (e.Event.ItemKind, e.Event.Type))
                .Select(g => new FeedEventCount(g.Key.ItemKind, g.Key.Type, g.Count(), g.Select(x => x.Inn).Distinct().Count()))
                .ToList());
    }

    [Fact]
    public async Task Server_feed_is_personal_and_logs_radar_funnel_for_pilot_metrics()
    {
        var store = new MemoryFeedStore();
        var insights = new CompanyInsightsService(_gateway, new CashflowForecaster(), new DecisionEngine(), _clock, _repository);
        var feed = new FeedService(insights, _repository, store, _clock);
        var coffee = SeedPersonas.Get("coffee").Inn;

        var result = await feed.BuildAsync(coffee, CancellationToken.None);
        Assert.Equal("radar", result.Items[0].Id);
        Assert.Contains(result.Items, i => i.Id == "n-horeca");
        Assert.DoesNotContain(result.Items, i => i.Id is "n-logistics" or "n-off");
        Assert.All(result.Items, i => Assert.NotEmpty(i.Why));
        Assert.True(result.Signals.CashGap);

        await feed.RecordAsync(coffee, [new FeedEvent("radar", FeedKind.Radar, FeedEventType.Impression), new FeedEvent("radar", FeedKind.Radar, FeedEventType.Click)], CancellationToken.None);
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12, ApplicationSource.Radar);
        while (await _pipeline.AdvanceAsync(app.Id, CancellationToken.None) == StepResult.Advanced) { }

        var metrics = await new PilotMetricsService(_repository, store, new DecisionEngine(), _clock).GetAsync(30, CancellationToken.None);
        Assert.Equal([1, 1, 1, 1, 0], metrics.RadarFunnel.Select(s => s.Count));
        Assert.Equal(1, metrics.AutoDecisionShare);
        Assert.Contains(metrics.Targets, t => t.Metric.Contains("радара") && t.Met == true);

        // После одобрения лента показывает статус заявки, а радар второй овердрафт не предлагает
        var after = await feed.BuildAsync(coffee, CancellationToken.None);
        Assert.DoesNotContain(after.Items, i => i.Id == "radar");
        Assert.Contains(after.Items, i => i.Id == $"status-{app.Id}");
    }

    [Fact]
    public async Task Feed_content_is_managed_by_bank_staff()
    {
        var store = new MemoryFeedStore();
        var cms = new FeedContentService(store, _clock);
        await Assert.ThrowsAsync<DomainException>(() => cms.SaveAsync(store.Articles[0] with { Kind = FeedKind.Radar }, "Аналитик", CancellationToken.None));
        var saved = await cms.SetActiveAsync("n-off", true, "Аналитик", CancellationToken.None);
        Assert.True(saved.Active);
        Assert.Equal("Аналитик", saved.UpdatedBy);
    }
}
