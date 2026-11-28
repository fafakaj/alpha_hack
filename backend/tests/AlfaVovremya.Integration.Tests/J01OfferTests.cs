using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Feed;
using AlfaVovremya.Application.Offers;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.Domain.Offers;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.TestKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AlfaVovremya.Integration.Tests;

/// <summary>J1: предложения, каналы, роль менеджера, ограничения, кампании и измерение — на настоящем PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
public sealed class J01OfferTests(PostgresFixture postgres)
{
    private const string Coffee = "165552601875";

    [Fact]
    public async Task Campaign_checks_the_whole_segment_when_the_bank_screen_is_full()
    {
        var clock = new FixedTimeProvider();
        await using var services = postgres.CreateServices(clock);
        await postgres.ResetAsync();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<OfferService>();
        var now = clock.GetUtcNow();
        var campaign = new OfferCampaign("Проверка", ProductCode.Express, null, 0, "manager", now);
        BankOffer Offer(string inn, ProductCode product) => new(inn,
            new(product, 100_000, 12, 0.2m, 0, false, null), OfferTrigger.Regular, [],
            OfferPolicy.Priority(OfferTrigger.Regular, false, null), false, false, false, "test", "test", new(0, default, 1), now);
        var sent = Offer(Coffee, ProductCode.Overdraft);
        sent.Send(OfferChannel.Campaign, "manager", now, campaignId: campaign.Id);
        var other = Offer(Coffee, ProductCode.Secured);
        other.Send(OfferChannel.Client, "manager", now);
        db.AddRange(campaign, sent, other, Offer(Coffee, ProductCode.Express));
        for (var n = 0; n < 500; n++) db.Add(Offer((7700000000L + n).ToString(), ProductCode.Express));
        await db.SaveChangesAsync(Ct);
        var preview = await service.PreviewAsync(campaign.Id, Ct);
        campaign.Launch(1, now);
        await db.SaveChangesAsync(Ct);
        await service.StopAsync(campaign.Id, Ct);
        Assert.False(sent.VisibleToClient(now));
        Assert.Equal(1, preview.ExcludedByFrequency);
        Assert.Equal(500, preview.Offers);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ApiFactory> ApiAsync() => new(await ApiFactory.CreateDatabaseAsync(postgres), new Dictionary<string, string?>
    {
        ["Pipeline:StepDelayMs"] = "0",
        ["Backoffice:Users:2:Login"] = "manager",
        ["Backoffice:Users:2:Password"] = "test-pass",
        ["Backoffice:Users:2:Name"] = "О. Белова",
        ["Backoffice:Users:2:Roles:0"] = "manager",
    });

    private static async Task<HttpClient> StaffAsync(ApiFactory api, string login)
    {
        var client = api.CreateClient();
        var token = await (await client.PostAsJsonAsync("/api/v1/backoffice/login", new { login, password = "test-pass" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        client.DefaultRequestHeaders.Authorization = new("Bearer", token.GetProperty("accessToken").GetString());
        return client;
    }

    private static async Task<JsonElement> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await client.SendAsync(new HttpRequestMessage(method, "/api/v1" + path) { Content = body is null ? null : JsonContent.Create(body) }, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(expected == response.StatusCode, $"{method} {path}: {(int)response.StatusCode} {text}");
        return text.Length > 0 ? JsonDocument.Parse(text).RootElement.Clone() : default;
    }

    private static Task<JsonElement> PostAsync(HttpClient c, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK) => SendAsync(c, HttpMethod.Post, path, body ?? new { }, expected);

    private static Task<JsonElement> GetAsync(HttpClient c, string path, HttpStatusCode expected = HttpStatusCode.OK) => SendAsync(c, HttpMethod.Get, path, null, expected);

    private static async Task<JsonElement> FirstAsync(HttpClient manager, string inn, string? product = null) =>
        (await GetAsync(manager, "/backoffice/offers")).EnumerateArray().First(o => o.GetProperty("companyInn").GetString() == inn && (product is null || o.GetProperty("product").GetString() == product));

    [Fact]
    public async Task J1_R2_expiring_limit_offers_one_renewal_under_the_existing_contract()
    {
        await using var api = await ApiAsync();
        using var client = await api.CreateClientForAsync(Coffee);
        using var manager = await StaffAsync(api, "manager");
        var application = await OutboxWorkerTests.SubmitAsync(api.Services, "coffee", ProductCode.Overdraft, 300_000, 12);
        var worker = PostgresFixture.CreateWorker(api.Services);
        for (var n = 0; n < 12 && await worker.ProcessBatchAsync(Ct) > 0; n++) { }
        await PostAsync(client, $"/companies/{Coffee}/applications/{application}/offer/accept");
        await PostAsync(client, $"/companies/{Coffee}/applications/{application}/sign");
        for (var n = 0; n < 12 && await worker.ProcessBatchAsync(Ct) > 0; n++) { }
        Guid loanId;
        DateOnly initialEnd;
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var loan = await db.Loans.SingleAsync(l => l.ApplicationId == application, Ct);
            loanId = loan.Id;
            initialEnd = loan.TermEnd;
            var threshold = loan.TermEnd.AddDays(-OfferPolicy.LimitExpiringDays);
            LoanSimulation.Run(loan, threshold.AddDays(-1), PaymentBehaviour.Pay, api.Clock.GetUtcNow());
            await db.SaveChangesAsync(Ct);
            var previous = await db.Outbox.CountAsync(m => m.Kind == AlfaVovremya.Application.Pipeline.OutboxKind.OfferScan && m.Step == Coffee, Ct);
            Assert.True(previous >= 1, "Получение свежего снимка при рассмотрении должно инициировать скан предложений");
            LoanSimulation.Run(loan, threshold, PaymentBehaviour.Pay, api.Clock.GetUtcNow());
            await db.SaveChangesAsync(Ct);
            Assert.Equal(previous + 1, await db.Outbox.CountAsync(m => m.Kind == AlfaVovremya.Application.Pipeline.OutboxKind.OfferScan && m.Step == Coffee, Ct));
        }
        await PostAsync(manager, "/backoffice/offers/scan", new { inn = Coffee });
        var invitation = await FirstAsync(manager, Coffee, "OVERDRAFT");
        Assert.Equal("LIMIT_EXPIRING", invitation.GetProperty("trigger").GetString());
        var id = invitation.GetProperty("id").GetGuid();
        await PostAsync(manager, $"/backoffice/offers/{id}/send");
        var received = Assert.Single((await GetAsync(client, $"/companies/{Coffee}/offers")).EnumerateArray());
        Assert.Equal(loanId, received.GetProperty("renewalLoanId").GetGuid());
        var body = new { graceMonths = 0, extendMonths = 12, reason = "Продлить действующий лимит", offerId = id };
        for (var retry = 0; retry < 2; retry++) await PostAsync(client, $"/companies/{Coffee}/loans/{loanId}/restructurings", body);
        await using var verify = api.Services.CreateAsyncScope();
        var saved = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var renewed = await saved.Loans.SingleAsync(Ct);
        Assert.Equal(initialEnd, renewed.TermEnd);
        var request = Assert.Single(renewed.Restructurings);
        Assert.Equal(1, await saved.Applications.CountAsync(Ct));
        Assert.Equal(OfferStatus.RenewalRequested, (await saved.BankOffers.SingleAsync(o => o.Id == id, Ct)).Status);
        using var analyst = await StaffAsync(api, "analyst");
        await PostAsync(analyst, $"/backoffice/loans/{loanId}/restructurings/{request.Id}/decision", new { approve = true, comment = "Продление подтверждено" });
        saved.ChangeTracker.Clear();
        Assert.Equal(initialEnd.AddMonths(12), (await saved.Loans.SingleAsync(Ct)).TermEnd);
        Assert.Equal(1, await saved.Applications.CountAsync(Ct));
    }

    [Fact]
    public async Task J1_R17_funnel_counts_actual_draws_and_times_each_channel()
    {
        await using var api = await ApiAsync();
        using var manager = await StaffAsync(api, "manager");
        var now = api.Clock.GetUtcNow();
        var factory = SeedPersonas.Get("factory").Inn;
        var first = await OutboxWorkerTests.SubmitAsync(api.Services, "factory", ProductCode.Secured, 25_000_000, 60);
        var second = await OutboxWorkerTests.SubmitAsync(api.Services, "coffee", ProductCode.Express, 1_200_000, 12);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        BankOffer Track(Guid id, string inn, ProductCode product, decimal amount, int months, int days, OfferChannel channel)
        {
            var offer = new BankOffer(inn, new(product, amount, months, 0.21m, 0, product == ProductCode.Secured, null),
                OfferTrigger.Regular, [], OfferPolicy.Priority(OfferTrigger.Regular, false, null), false, false, false,
                "test", "test", new(0, default, 1), now.AddDays(-10));
            offer.Send(channel, "manager", now.AddDays(-days));
            offer.Apply(id, now);
            db.BankOffers.Add(offer);
            return offer;
        }
        Track(first, factory, ProductCode.Secured, 25_000_000, 60, 2, OfferChannel.Client).Finish(true, now);
        Track(second, Coffee, ProductCode.Express, 1_200_000, 12, 6, OfferChannel.Campaign);
        var loan = Loan.Open(first, factory, ProductCode.Secured, null,
            new Offer(25_000_000, 60, 0.21m, 0, 0, Tranches: [new(1, 10_000_000, 0, "Станки", "Договор"),
                new(2, 8_000_000, 3, "Монтаж", "Акт"), new(3, 7_000_000, 6, "Пуск", "Акт пуска")]), now);
        db.Loans.Add(loan);
        await db.SaveChangesAsync(Ct);
        var metrics = await GetAsync(manager, "/backoffice/offers/metrics");
        Assert.Equal(10_000_000m, metrics.GetProperty("total").GetProperty("disbursedAmount").GetDecimal());
        Assert.Equal(4d, metrics.GetProperty("medianDaysToApply").GetDouble());
        var channels = metrics.GetProperty("byChannel").EnumerateArray().ToDictionary(r => r.GetProperty("key").GetString()!);
        Assert.Equal(2d, channels["Client"].GetProperty("medianDaysToApply").GetDouble());
        Assert.Equal(6d, channels["Campaign"].GetProperty("medianDaysToApply").GetDouble());
        loan.AttachTrancheDocument(new(Guid.NewGuid(), 1, TrancheDocumentKind.UsageProof, "act.pdf", "application/pdf", 2, now));
        loan.AttachTrancheDocument(new(Guid.NewGuid(), 2, TrancheDocumentKind.Basis, "bill.pdf", "application/pdf", 2, now));
        var facts = new TrancheFacts([], 25_000_000, 25_000_000);
        loan.RequestTranche(2, facts, now);
        loan.ApproveTranche(2, facts, "Аналитик", "analyst", null, false, now);
        await db.SaveChangesAsync(Ct);
        var updated = (await GetAsync(manager, "/backoffice/offers/metrics")).GetProperty("total");
        Assert.Equal(18_000_000m, updated.GetProperty("disbursedAmount").GetDecimal());
        Assert.Equal(1, updated.GetProperty("disbursed").GetInt32());
    }

    [Fact]
    // verifies: J1-R4
    public async Task J1_acceptance_scan_send_view_apply_disburse_and_funnel()
    {
        await using var api = await ApiAsync();
        using var manager = await StaffAsync(api, "manager");
        using var client = await api.CreateClientForAsync(Coffee);
        await SendAsync(client, HttpMethod.Put, $"/companies/{Coffee}/offer-preferences", new { enabled = true, softBureau = true });

        var scan = await PostAsync(manager, "/backoffice/offers/scan", new { });
        var withOffers = scan.EnumerateArray().Count(r => r.GetProperty("created").GetInt32() > 0);
        Assert.True(withOffers >= 3, scan.ToString());
        Assert.All(scan.EnumerateArray().Where(r => r.GetProperty("created").GetInt32() == 0), r => Assert.NotEmpty(r.GetProperty("skipped").EnumerateArray())); // почему нет — объяснено

        var offer = await FirstAsync(manager, Coffee, "OVERDRAFT");
        Assert.Equal("CASH_GAP", offer.GetProperty("trigger").GetString());
        Assert.Equal("Horeca", offer.GetProperty("industry").GetString());
        var id = offer.GetProperty("id").GetGuid();
        Assert.Empty((await GetAsync(client, $"/companies/{Coffee}/offers")).EnumerateArray()); // не отправлено — не видно
        await PostAsync(client, $"/companies/{Coffee}/offers/{id}/view", expected: HttpStatusCode.NotFound);
        await PostAsync(manager, $"/backoffice/offers/{id}/send");
        var seen = Assert.Single((await GetAsync(client, $"/companies/{Coffee}/offers")).EnumerateArray());
        Assert.Equal(id, seen.GetProperty("id").GetGuid());
        await PostAsync(client, $"/companies/{Coffee}/offers/{id}/view");

        var created = await PostAsync(client, $"/companies/{Coffee}/applications", new
        {
            product = "OVERDRAFT", amount = seen.GetProperty("amount").GetDecimal(), termMonths = seen.GetProperty("termMonths").GetInt32(), purpose = "Кассовый разрыв", collateral = false, umbrella = false,
            consents = new { creditBureau = true, personalData = true, taxData = true }, offerId = id, source = "BANK_OFFER",
        }, HttpStatusCode.Created);
        Assert.Equal("BANK_OFFER", created.GetProperty("source").GetString());
        var application = created.GetProperty("id").GetGuid();
        var worker = PostgresFixture.CreateWorker(api.Services);
        for (var i = 0; i < 10 && await worker.ProcessBatchAsync(Ct) > 0; i++) { }
        // Предложение = решению заявки на тех же данных
        var decided = await GetAsync(client, $"/companies/{Coffee}/applications/{application}");
        Assert.Equal("APPROVED", decided.GetProperty("status").GetString());
        Assert.Equal(seen.GetProperty("rate").GetDecimal(), decided.GetProperty("decision").GetProperty("offer").GetProperty("rate").GetDecimal());
        await PostAsync(client, $"/companies/{Coffee}/applications/{application}/offer/accept");
        await PostAsync(client, $"/companies/{Coffee}/applications/{application}/sign");
        for (var i = 0; i < 10 && await worker.ProcessBatchAsync(Ct) > 0; i++) { }

        var total = (await GetAsync(manager, "/backoffice/offers/metrics")).GetProperty("total");
        Assert.Equal(0m, total.GetProperty("disbursedAmount").GetDecimal());
        Assert.Equal((1, 1, 1, 1), (total.GetProperty("sent").GetInt32(), total.GetProperty("viewed").GetInt32(), total.GetProperty("applied").GetInt32(), total.GetProperty("disbursed").GetInt32()));
        Assert.Contains("Данных мало", (await GetAsync(manager, "/backoffice/offers/metrics")).GetProperty("effectNote").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task J1_R12_manager_sees_no_risk_assessment_and_decides_nothing()
    {
        await using var api = await ApiAsync();
        using var manager = await StaffAsync(api, "manager");
        using var analyst = await StaffAsync(api, "analyst");
        using var marketing = await StaffAsync(api, "marketing");
        using var client = await api.CreateClientForAsync(Coffee);
        await PostAsync(manager, "/backoffice/offers/scan", new { inn = Coffee });
        var id = (await FirstAsync(manager, Coffee)).GetProperty("id").GetGuid();
        await PostAsync(manager, $"/backoffice/offers/{id}/send");
        foreach (var json in new[] { (await GetAsync(manager, "/backoffice/offers")).ToString(), (await GetAsync(manager, $"/backoffice/offers/{id}")).ToString(), (await GetAsync(client, $"/companies/{Coffee}/offers")).ToString() })
            foreach (var secret in new[] { "\"pd\"", "grade", "score", "dscr", "internal", "snapshot" })
                Assert.DoesNotContain(secret, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("priority", (await GetAsync(client, $"/companies/{Coffee}/offers")).ToString(), StringComparison.OrdinalIgnoreCase);

        foreach (var path in new[] { "/backoffice/applications", "/backoffice/loans", "/backoffice/metrics", $"/backoffice/applications/{Guid.NewGuid()}" })
            await GetAsync(manager, path, HttpStatusCode.Forbidden);
        await PostAsync(analyst, $"/backoffice/offers/{id}/withdraw", expected: HttpStatusCode.Forbidden);
        await GetAsync(analyst, "/backoffice/offers", HttpStatusCode.Forbidden);
        await PostAsync(marketing, $"/backoffice/offers/{id}/send", expected: HttpStatusCode.Forbidden); // маркетинг запускает кампании, а не отправляет по одному
        await PostAsync(manager, $"/backoffice/campaigns/{Guid.NewGuid()}/launch", expected: HttpStatusCode.Forbidden);
        await GetAsync(client, "/backoffice/offers", HttpStatusCode.Forbidden);
        await GetAsync(api.CreateClient(), "/backoffice/offers", HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task J1_R9_foreign_expired_and_wrong_product_offers_are_refused()
    {
        await using var api = await ApiAsync();
        using var manager = await StaffAsync(api, "manager");
        using var client = await api.CreateClientForAsync(Coffee);
        using var stranger = await api.CreateClientForAsync("5260913900");
        await PostAsync(manager, "/backoffice/offers/scan", new { inn = Coffee });
        var offer = await FirstAsync(manager, Coffee, "OVERDRAFT");
        var id = offer.GetProperty("id").GetGuid();
        await PostAsync(manager, $"/backoffice/offers/{id}/send");
        object Body(string product, decimal amount, int term) => new { product, amount, termMonths = term, purpose = "Цель", collateral = false, umbrella = false, consents = new { creditBureau = true, personalData = true, taxData = true }, offerId = id };
        await PostAsync(stranger, "/companies/5260913900/applications", Body("OVERDRAFT", 500_000, 12), HttpStatusCode.NotFound);
        await PostAsync(client, $"/companies/{Coffee}/applications", Body("EXPRESS", 500_000, 24), HttpStatusCode.UnprocessableEntity);
        await PostAsync(stranger, $"/companies/5260913900/offers/{id}/dismiss", new { reason = "x" }, HttpStatusCode.NotFound);
        api.Clock.Now = api.Clock.Now.AddDays(OfferPolicy.ValidDays + 1);
        using var again = await api.CreateClientForAsync(Coffee);
        Assert.Empty((await GetAsync(again, $"/companies/{Coffee}/offers")).EnumerateArray());
        await PostAsync(again, $"/companies/{Coffee}/applications", Body("OVERDRAFT", 450_000, 12), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task J1_R5_exclusions_one_by_one()
    {
        await using var api = await ApiAsync();
        using var manager = await StaffAsync(api, "manager");
        using var client = await api.CreateClientForAsync(Coffee);

        async Task<string> SkipsAsync() => (await PostAsync(manager, "/backoffice/offers/scan", new { inn = Coffee }))[0].ToString();

        await SkipsAsync();
        Assert.Contains("Открытое предложение уже есть", await SkipsAsync(), StringComparison.Ordinal);

        var overdraft = (await FirstAsync(manager, Coffee, "OVERDRAFT")).GetProperty("id").GetGuid();
        await PostAsync(manager, $"/backoffice/offers/{overdraft}/send");
        await PostAsync(client, $"/companies/{Coffee}/offers/{overdraft}/dismiss", new { reason = "" }, HttpStatusCode.UnprocessableEntity);
        await PostAsync(client, $"/companies/{Coffee}/offers/{overdraft}/dismiss", new { reason = "Не нужно сейчас" });
        Assert.Contains("Клиент закрыл предложение", await SkipsAsync(), StringComparison.Ordinal);

        // Не больше двух отправок за 30 дней: одна уже была
        var others = (await GetAsync(manager, "/backoffice/offers")).EnumerateArray().Where(o => o.GetProperty("companyInn").GetString() == Coffee && o.GetProperty("status").GetString() == "NEW").Select(o => o.GetProperty("id").GetGuid()).ToList();
        if (others.Count > 0) await PostAsync(manager, $"/backoffice/offers/{others[0]}/send");
        if (others.Count > 1) await PostAsync(manager, $"/backoffice/offers/{others[1]}/send", expected: HttpStatusCode.UnprocessableEntity);

        await SendAsync(client, HttpMethod.Put, $"/companies/{Coffee}/offer-preferences", new { enabled = false, softBureau = false });
        Assert.Contains("отключил", await SkipsAsync(), StringComparison.Ordinal);
        Assert.Empty((await GetAsync(client, $"/companies/{Coffee}/offers")).EnumerateArray());
    }

    [Fact]
    // verifies: J3-R16
    public async Task J1_R5_overdue_blocks_offers()
    {
        await using var api = await ApiAsync();
        using var manager = await StaffAsync(api, "manager");
        var id = await OutboxWorkerTests.SubmitAsync(api.Services, "coffee", AlfaVovremya.Domain.Products.ProductCode.Express, 1_200_000, 12);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var loan = AlfaVovremya.Domain.Lending.Loan.Open(id, Coffee, AlfaVovremya.Domain.Products.ProductCode.Express, null, new AlfaVovremya.Domain.Scoring.Offer(1_200_000, 12, 0.24m, 0, 0), api.Clock.GetUtcNow());
            for (var i = 0; i < 40; i++) loan.ProcessDay(loan.BusinessDate.AddDays(1), api.Clock.GetUtcNow());
            db.Loans.Add(loan);
            await db.SaveChangesAsync(Ct);
        }
        Assert.Contains("просрочка", (await PostAsync(manager, "/backoffice/offers/scan", new { inn = Coffee }))[0].ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task J1_R16_control_group_is_calculated_but_never_shown()
    {
        var clock = new FixedTimeProvider();
        await using var services = postgres.CreateServices(clock, configure: s => s.Replace(ServiceDescriptor.Singleton(new RadarControlGroup(100))));
        await postgres.ResetAsync();
        await using var scope = services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<OfferScanner>().ScanAsync(Coffee, Ct);
        Assert.All(result.Created, o => Assert.True(o.Control));
        var service = scope.ServiceProvider.GetRequiredService<OfferService>();
        await Assert.ThrowsAsync<DomainException>(() => service.SendAsync(result.Created[0].Id, "О. Белова", Ct));
        Assert.Empty(await service.ListForClientAsync(Coffee, Ct));
    }

    [Fact]
    public async Task J1_R14_campaign_preview_launch_by_marketing_and_stop()
    {
        await using var api = await ApiAsync();
        using var manager = await StaffAsync(api, "manager");
        using var marketing = await StaffAsync(api, "marketing");
        using var client = await api.CreateClientForAsync(Coffee);
        await PostAsync(manager, "/backoffice/offers/scan", new { });
        var campaign = (await PostAsync(manager, "/backoffice/campaigns", new { name = "Разрывы ноября", product = "OVERDRAFT" })).GetProperty("id").GetGuid();
        var preview = await GetAsync(manager, $"/backoffice/campaigns/{campaign}/preview");
        Assert.True(preview.GetProperty("offers").GetInt32() >= 1);
        var launched = await PostAsync(marketing, $"/backoffice/campaigns/{campaign}/launch");
        Assert.Equal(preview.GetProperty("offers").GetInt32(), launched.GetProperty("sent").GetInt32());
        await PostAsync(marketing, $"/backoffice/campaigns/{campaign}/launch", expected: HttpStatusCode.UnprocessableEntity);
        Assert.Single((await GetAsync(client, $"/companies/{Coffee}/offers")).EnumerateArray());
        await PostAsync(marketing, $"/backoffice/campaigns/{campaign}/stop");
        Assert.Empty((await GetAsync(client, $"/companies/{Coffee}/offers")).EnumerateArray());
    }

    [Fact]
    public async Task J1_R10_agent_learns_about_the_offer_only_with_active_access()
    {
        await using var api = await ApiAsync();
        using var manager = await StaffAsync(api, "manager");
        await PostAsync(manager, "/backoffice/offers/scan", new { inn = Coffee });
        var id = (await FirstAsync(manager, Coffee)).GetProperty("id").GetGuid();
        await PostAsync(manager, $"/backoffice/offers/{id}/assign", new { agentId = StubAgentDirectory.Sokolova.Id }, HttpStatusCode.UnprocessableEntity);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var mandates = scope.ServiceProvider.GetRequiredService<AgentMandateService>();
            var mandate = await mandates.RequestAsync(StubAgentDirectory.Sokolova, Coffee, MandateRights.All, 30, Ct);
            await mandates.ConfirmAsync(Coffee, mandate.Id, "Анна", Ct);
        }
        await PostAsync(manager, $"/backoffice/offers/{id}/assign", new { agentId = StubAgentDirectory.Sokolova.Id });
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<OfferService>();
            Assert.Single(await service.ListForAgentAsync(StubAgentDirectory.Sokolova, Ct));
            Assert.Empty(await service.ListForAgentAsync(StubAgentDirectory.Demin, Ct));
            var mandate = (await scope.ServiceProvider.GetRequiredService<IAgentRepository>().ListMandatesByCompanyAsync(Coffee, Ct)).Single();
            await scope.ServiceProvider.GetRequiredService<AgentMandateService>().RevokeAsync(Coffee, mandate.Id, "Анна", Ct);
            Assert.Empty(await service.ListForAgentAsync(StubAgentDirectory.Sokolova, Ct)); // отозвали доступ — предложение исчезло
        }
    }

    [Fact]
    // verifies: J1-R3
    public async Task J1_R1_two_scans_at_once_leave_one_open_offer_per_product()
    {
        await postgres.ResetAsync();
        await using var services = postgres.CreateServices(new FixedTimeProvider());
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<OfferScanner>().ScanAsync(Coffee, Ct);
        }));
        await using var check = services.CreateAsyncScope();
        var open = await check.ServiceProvider.GetRequiredService<AppDbContext>().BankOffers.Where(o => o.CompanyInn == Coffee).ToListAsync(Ct);
        Assert.NotEmpty(open);
        Assert.Equal(open.Select(o => o.Product).Distinct().Count(), open.Count);
    }
}
