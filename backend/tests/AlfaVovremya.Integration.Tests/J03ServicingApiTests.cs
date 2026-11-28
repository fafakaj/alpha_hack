using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AlfaVovremya.Application.Lending;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>J3 и J2 через API на настоящем PostgreSQL: досрочное, новый график, сторно, сигналы, выгрузка, транши, вознаграждение, одновременные решения.</summary>
[Collection(PostgresCollection.Name)]
public sealed class J03ServicingApiTests(PostgresFixture postgres)
{
    private const string Coffee = "165552601875";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ApiFactory> ApiAsync() => new(await ApiFactory.CreateDatabaseAsync(postgres), new Dictionary<string, string?>
    {
        ["Demo:AllowTimeTravel"] = "true",
        ["Backoffice:Users:2:Login"] = "analyst2",
        ["Backoffice:Users:2:Password"] = "test-pass",
        ["Backoffice:Users:2:Name"] = "И. Петров",
    });

    private static async Task<Guid> LoanAsync(ApiFactory api, string persona = "coffee", ProductCode product = ProductCode.Express, decimal amount = 1_200_000, int months = 12, IReadOnlyList<PlannedTranche>? plan = null)
    {
        var id = await OutboxWorkerTests.SubmitAsync(api.Services, persona, product, amount, months);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var application = await db.Applications.FirstAsync(a => a.Id == id, Ct);
        var offer = DecisionEngine.MakeOffer(ProductCatalog.Get(product), amount, months, 0.21m) with { Tranches = plan };
        var loan = Loan.Open(id, application.CompanyInn, product, "agent-1", offer, api.Clock.GetUtcNow());
        db.Loans.Add(loan);
        await db.SaveChangesAsync(Ct);
        return loan.Id;
    }

    private static async Task<HttpClient> StaffAsync(ApiFactory api, string login = "analyst")
    {
        var client = api.CreateClient();
        var token = await (await client.PostAsJsonAsync("/api/v1/backoffice/login", new { login, password = "test-pass" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        client.DefaultRequestHeaders.Authorization = new("Bearer", token.GetProperty("accessToken").GetString());
        return client;
    }

    private static async Task AdvanceAsync(ApiFactory api, HttpClient analyst, Guid id, object body)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await analyst.PostAsJsonAsync($"/api/v1/demo/loans/{id}/advance", body, Ct)).StatusCode);
        Assert.Equal(1, await PostgresFixture.CreateWorker(api.Services).ProcessBatchAsync(Ct, OutboxKind.LoanDay));
    }

    private static async Task<JsonElement> PostAsync(HttpClient client, string path, object? body = null, string? key = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1" + path) { Content = JsonContent.Create(body ?? new { }) };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(expected == response.StatusCode, $"{path}: {(int)response.StatusCode} {text}");
        return text.Length > 0 ? JsonDocument.Parse(text).RootElement : default;
    }

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, string path, string kind)
    {
        var file = new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-1.4 test"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        return client.PostAsync("/api/v1" + path, new MultipartFormDataContent { { file, "file", "akt.pdf" }, { new StringContent(kind), "kind" } }, Ct);
    }

    /// <summary>Приёмка J3: платёж → падение поступлений → сигнал до даты → пропуск → просрочка → новый график → досрочное → закрыт.</summary>
    [Fact]
    // verifies: J3-R21
    public async Task J3_acceptance_story_end_to_end()
    {
        await using var api = await ApiAsync();
        var id = await LoanAsync(api);
        using var client = await api.CreateClientForAsync(Coffee);
        using var analyst = await StaffAsync(api);
        var mine = $"/companies/{Coffee}/loans/{id}";
        var bank = $"/backoffice/loans/{id}";

        await AdvanceAsync(api, analyst, id, new { months = 1, behaviour = "PAY" });
        await AdvanceAsync(api, analyst, id, new { days = 10, behaviour = "MISS" });
        api.Gateway.IncomeFactor = 0m;
        await using (var scope = api.Services.CreateAsyncScope())
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<LoanSignalService>().RefreshCompanyAsync(Coffee, Ct));

        var loan = (await client.GetFromJsonAsync<JsonElement>("/api/v1" + mine, Ct)).GetProperty("loan");
        var codes = loan.GetProperty("signals").EnumerateArray().Select(s => s.GetProperty("code").GetString()).ToList();
        Assert.Contains("INCOME_DROP", codes);
        Assert.Contains("SHORT_FOR_PAYMENT", codes);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var notes = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Notifications.Where(n => n.LoanId == id).ToListAsync(Ct);
            Assert.Equal(codes.Count * 2, notes.Count); // клиенту и банку, агенту — ничего
        }
        Assert.Single((await analyst.GetFromJsonAsync<JsonElement>("/api/v1/backoffice/loans?signal=INCOME_DROP", Ct)).GetProperty("loans").EnumerateArray());

        await AdvanceAsync(api, analyst, id, new { months = 1, behaviour = "MISS" });
        Assert.Equal("OVERDUE", (await client.GetFromJsonAsync<JsonElement>("/api/v1" + mine, Ct)).GetProperty("loan").GetProperty("status").GetString());

        var preview = await PostAsync(client, mine + "/restructurings/preview", new { graceMonths = 2, extendMonths = 6 });
        Assert.True(preview.GetProperty("newPayment").GetDecimal() < preview.GetProperty("oldPayment").GetDecimal());
        await PostAsync(client, mine + "/restructurings", new { graceMonths = 2, extendMonths = 6, reason = "Спад продаж" });
        await PostAsync(client, mine + "/restructurings", new { graceMonths = 1, extendMonths = 0, reason = "Ещё" }, expected: HttpStatusCode.UnprocessableEntity);
        var card = await analyst.GetFromJsonAsync<JsonElement>("/api/v1" + bank, Ct);
        Assert.True(card.GetProperty("restructuringDscr").GetDouble() > 1);
        Assert.Single((await analyst.GetFromJsonAsync<JsonElement>("/api/v1/backoffice/loans", Ct)).GetProperty("requests").EnumerateArray());
        var request = card.GetProperty("details").GetProperty("restructurings")[0].GetProperty("id").GetGuid();
        await PostAsync(client, bank + $"/restructurings/{request}/decision", new { approve = true }, expected: HttpStatusCode.Forbidden);
        var decided = await PostAsync(analyst, bank + $"/restructurings/{request}/decision", new { approve = true });
        Assert.Equal("RESTRUCTURED", decided.GetProperty("details").GetProperty("loan").GetProperty("status").GetString());

        var penalty = decided.GetProperty("details").GetProperty("loan").GetProperty("dueNow").GetDecimal();
        await PostAsync(client, mine + "/payments", new { amount = penalty }, "pen");
        var quote = await PostAsync(client, mine + "/early-repayment/quote", new { mode = "SHORTER_TERM" });
        var total = quote.GetProperty("total").GetDecimal();
        await PostAsync(client, mine + "/early-repayment", new { mode = "SHORTER_TERM", expectedTotal = total + 1 }, "e0", HttpStatusCode.UnprocessableEntity);
        await PostAsync(client, mine + "/early-repayment", new { mode = "SHORTER_TERM", expectedTotal = total }, null, HttpStatusCode.UnprocessableEntity);
        var closed = await PostAsync(client, mine + "/early-repayment", new { mode = "SHORTER_TERM", expectedTotal = total }, "e1");
        Assert.Equal("CLOSED", closed.GetProperty("loan").GetProperty("status").GetString());
        await PostAsync(client, mine + "/early-repayment", new { mode = "SHORTER_TERM", expectedTotal = total }, "e1"); // повтор

        Assert.Empty((await analyst.GetFromJsonAsync<JsonElement>("/api/v1" + bank, Ct)).GetProperty("discrepancies").EnumerateArray());
        var csv = await client.GetStringAsync($"/api/v1{mine}/export?kind=operations", Ct);
        Assert.Contains("Досрочное погашение", csv, StringComparison.Ordinal);
        Assert.Contains("Основной долг", await client.GetStringAsync($"/api/v1{mine}/export?kind=schedule", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task J3_R12_reversal_is_for_the_analyst_only_and_needs_a_reason()
    {
        await using var api = await ApiAsync();
        var id = await LoanAsync(api);
        using var client = await api.CreateClientForAsync(Coffee);
        using var analyst = await StaffAsync(api);
        var paid = await PostAsync(client, $"/companies/{Coffee}/loans/{id}/payments", new { amount = 50_000 }, "p");
        Assert.DoesNotContain(paid.GetProperty("availableActions").EnumerateArray(), a => a.GetProperty("code").GetString() == "REVERSE");
        var operation = paid.GetProperty("operations")[0].GetProperty("id").GetGuid();
        var path = $"/backoffice/loans/{id}/operations/{operation}/reversal";
        await PostAsync(client, path, new { reason = "x" }, expected: HttpStatusCode.Forbidden);
        await PostAsync(analyst, path, new { reason = "" }, expected: HttpStatusCode.UnprocessableEntity);
        var card = await PostAsync(analyst, path, new { reason = "Ошибочный платёж" });
        Assert.Equal(0, card.GetProperty("details").GetProperty("loan").GetProperty("advanceBalance").GetDecimal());
        Assert.Equal("REVERSAL", card.GetProperty("details").GetProperty("operations")[0].GetProperty("kind").GetString());
        await PostAsync(analyst, path, new { reason = "Ещё раз" }, expected: HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task J3_R4_daily_reconciliation_finds_a_broken_balance_and_the_metric_shows_it()
    {
        await using var api = await ApiAsync();
        var good = await LoanAsync(api);
        var reconciler = ActivatorUtilities.CreateInstance<LoanReconciler>(api.Services);
        Assert.Equal((1, 0), await reconciler.RunAsync(Ct));
        await using (var scope = api.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlAsync($"""UPDATE loans SET "PenaltyDue" = 5 WHERE "Id" = {good}""", Ct);
        Assert.Equal((1, 1), await reconciler.RunAsync(Ct));
        using var analyst = await StaffAsync(api);
        var row = (await analyst.GetFromJsonAsync<JsonElement>("/api/v1/backoffice/loans", Ct)).GetProperty("loans")[0];
        Assert.Contains("пени", row.GetProperty("discrepancy").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task J2_R12_only_borrower_signs_analysts_amendment_and_new_dates_persist()
    {
        await using var api = await ApiAsync();
        var inn = AlfaVovremya.TestKit.SeedPersonas.Get("factory").Inn;
        PlannedTranche[] plan = [new(1, 10_000_000, 0, "Станки", "Договор"), new(2, 15_000_000, 3, "Монтаж", "Акт")];
        var id = await LoanAsync(api, "factory", ProductCode.Secured, 25_000_000, 60, plan);
        using var owner = await api.CreateClientForAsync(inn);
        using var analyst = await StaffAsync(api);
        using var stranger = await api.CreateClientForAsync(Coffee);
        var path = $"/backoffice/loans/{id}/plan-changes";
        plan[1] = plan[1] with { Month = 4 };
        await PostAsync(owner, path, new { plan }, expected: HttpStatusCode.Forbidden);
        var draft = (await PostAsync(analyst, path, new { plan })).GetProperty("details");
        var before = draft.GetProperty("tranches")[1].GetProperty("plannedOn").GetDateTime();
        var change = draft.GetProperty("planChange").GetProperty("id").GetGuid();
        var sign = $"/companies/{inn}/loans/{id}/plan-changes/{change}/sign";
        await PostAsync(stranger, sign, expected: HttpStatusCode.Forbidden);
        await PostAsync(owner, sign);
        await PostAsync(owner, sign);
        var signed = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/companies/{inn}/loans/{id}", Ct);
        Assert.Equal(before.AddMonths(1), signed.GetProperty("tranches")[1].GetProperty("plannedOn").GetDateTime());
        Assert.NotEqual(JsonValueKind.Null, signed.GetProperty("planChange").GetProperty("signedAt").ValueKind);
    }

    [Fact]
    public async Task J3_R11_posted_income_is_visible_once_on_the_loan()
    {
        await using var api = await ApiAsync();
        var id = await LoanAsync(api, "coffee", ProductCode.Overdraft, 500_000);
        using var owner = await api.CreateClientForAsync(Coffee);
        using var analyst = await StaffAsync(api);
        var path = $"/backoffice/loans/{id}/account-incomes";
        var body = new { inn = Coffee, reference = "clearing-12", amount = 90_000, bookedOn = BankDay.Of(api.Clock.GetUtcNow()) };
        await PostAsync(owner, path, body, expected: HttpStatusCode.Forbidden);
        await PostAsync(owner, $"/companies/{Coffee}/loans/{id}/draws", new { amount = 50_000 }, key: "draw-before-posting");
        var first = await PostAsync(analyst, path, body);
        var retry = await PostAsync(analyst, path, body);
        Assert.Equal(50_000, first.GetProperty("repaid").GetDecimal());
        Assert.Equal(40_000, retry.GetProperty("remaining").GetDecimal());
        var details = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/companies/{Coffee}/loans/{id}", Ct);
        Assert.Equal(0m, details.GetProperty("loan").GetProperty("overdraftDebt").GetDecimal());
        Assert.Single(details.GetProperty("operations").EnumerateArray(), op => op.GetProperty("kind").GetString() == "ACCOUNT_INCOME");
    }

    [Fact]
    public async Task J2_acceptance_tranches_documents_decision_and_commission_per_tranche()
    {
        await using var api = await ApiAsync();
        var factory = AlfaVovremya.TestKit.SeedPersonas.All.Single(p => p.Id == "factory").Inn;
        PlannedTranche[] plan = [new(1, 10_000_000, 0, "Станки", "Договор"), new(2, 8_000_000, 3, "Монтаж", "Акт"), new(3, 7_000_000, 6, "Пуск", "Акт пуска")];
        var id = await LoanAsync(api, "factory", ProductCode.Secured, 25_000_000, 60, plan);
        using var client = await api.CreateClientForAsync(factory);
        using var analyst = await StaffAsync(api);
        using var second = await StaffAsync(api, "analyst2");
        var mine = $"/companies/{factory}/loans/{id}";

        async Task<decimal> ActualDisbursement()
        {
            await using var scope = api.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var applicationId = await db.Loans.Where(l => l.Id == id).Select(l => l.ApplicationId).SingleAsync(Ct);
            var repo = scope.ServiceProvider.GetRequiredService<AlfaVovremya.Application.Lending.ILoanRepository>();
            return (await repo.DisbursementsAsync([applicationId], Ct))[applicationId];
        }
        Assert.Equal(10_000_000m, await ActualDisbursement());
        Assert.Equal(10_000_000, (await client.GetFromJsonAsync<JsonElement>("/api/v1" + mine, Ct)).GetProperty("loan").GetProperty("principalOutstanding").GetDecimal());
        await PostAsync(client, mine + "/tranches/2/request", expected: HttpStatusCode.UnprocessableEntity); // документов нет
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(client, mine + "/tranches/1/documents", "USAGE_PROOF")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(client, mine + "/tranches/2/documents", "BASIS")).StatusCode);
        Assert.All((await client.GetFromJsonAsync<JsonElement>($"/api/v1{mine}/tranches/2/checks", Ct)).EnumerateArray(), c => Assert.True(c.GetProperty("passed").GetBoolean(), c.ToString()));
        await PostAsync(client, mine + "/tranches/2/request");
        await PostAsync(client, mine + "/tranches/2/request", expected: HttpStatusCode.UnprocessableEntity);

        // Два аналитика решают одновременно: выдача одна
        var both = await Task.WhenAll(new[] { analyst, second }.Select(c => c.PostAsJsonAsync($"/api/v1/backoffice/loans/{id}/tranches/2/decision", new { verdict = "APPROVE" }, Ct)));
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(both, r => r.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict);
        var loan = await client.GetFromJsonAsync<JsonElement>("/api/v1" + mine, Ct);
        Assert.Equal(18_000_000, loan.GetProperty("loan").GetProperty("principalOutstanding").GetDecimal());
        Assert.Equal(18_000_000m, await ActualDisbursement());
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var commission = Assert.Single(await db.AgentCommissions.ToListAsync(Ct));
        Assert.Equal((2, 40_000m), (commission.TrancheNo, commission.Amount));

        var document = loan.GetProperty("tranches")[1].GetProperty("documents")[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await analyst.GetAsync($"/api/v1/backoffice/loans/{id}/documents/{document}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/backoffice/loans/{id}/documents/{document}", Ct)).StatusCode);
        using var stranger = await api.CreateClientForAsync(Coffee);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/companies/{Coffee}/loans/{id}/tranches/3/checks", Ct)).StatusCode);

        var cancelled = await PostAsync(client, mine + "/tranches/3/cancel");
        Assert.Equal(0, cancelled.GetProperty("loan").GetProperty("undrawnAmount").GetDecimal());
    }

    [Fact]
    public async Task J2_R16_advice_endpoint_and_plan_travel_with_the_application()
    {
        await using var api = await ApiAsync();
        var factory = AlfaVovremya.TestKit.SeedPersonas.All.Single(p => p.Id == "factory").Inn;
        using var client = await api.CreateClientForAsync(factory);
        var plan = new[] { new { no = 1, amount = 20_000_000, month = 0, purpose = "Станки", document = "Договор" }, new { no = 2, amount = 25_000_000, month = 4, purpose = "Монтаж", document = "Акт" } };
        var advice = await PostAsync(client, $"/companies/{factory}/tranche-advice", new { product = "SECURED", amount = 45_000_000, termMonths = 60, purpose = "Модернизация производства", plan });
        Assert.Equal(("PARTS", false), (advice.GetProperty("advice").GetString(), advice.GetProperty("isExample").GetBoolean()));
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync($"/api/v1/companies/{factory}/tranche-advice", new { product = "EXPRESS", amount = 1_000_000, termMonths = 12 }, Ct)).StatusCode);

        object Body(object? tranches) => new
        {
            product = "SECURED", amount = 45_000_000, termMonths = 60, purpose = "Модернизация производства", collateral = true, umbrella = false, collateralType = "REAL_ESTATE", collateralValue = 120_000_000,
            consents = new { creditBureau = true, personalData = true, taxData = true }, tranches,
            trancheAdvice = new { advice = "PARTS", benefit = advice.GetProperty("benefit").GetDecimal(), choice = "APPLIED" },
        };
        var bad = new[] { plan[0], plan[1] with { amount = 1 } };
        await PostAsync(client, $"/companies/{factory}/applications", Body(bad), "a", HttpStatusCode.UnprocessableEntity);
        var created = await PostAsync(client, $"/companies/{factory}/applications", Body(plan), "b", HttpStatusCode.Created);
        Assert.Equal(2, created.GetProperty("tranches").GetArrayLength());
        Assert.Equal("APPLIED", created.GetProperty("trancheAdvice").GetProperty("choice").GetString());
        await PostAsync(client, $"/companies/{factory}/applications", Body(plan), "b"); // повтор с тем же ключом и планом
    }
}
