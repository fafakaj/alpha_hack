using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>J3-R18…R19, F2-R3: API кредита целиком — клиент, портфель, имитация времени, права.</summary>
[Collection(PostgresCollection.Name)]
public sealed class J03LoanApiTests(PostgresFixture postgres)
{
    private const string Inn = "165552601875";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ApiFactory> ApiAsync(bool timeTravel = true) =>
        new(await ApiFactory.CreateDatabaseAsync(postgres), new Dictionary<string, string?> { ["Demo:AllowTimeTravel"] = timeTravel.ToString(), ["Demo:AllowReset"] = (!timeTravel).ToString() });

    private static async Task<Guid> LoanAsync(ApiFactory api)
    {
        var id = await OutboxWorkerTests.SubmitAsync(api.Services, "coffee", ProductCode.Express, 1_200_000, 12);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var payment = Finance.AnnuityPayment(1_200_000, 0.24m, 12);
        var loan = Loan.Open(id, Inn, ProductCode.Express, "agent-1", new Offer(1_200_000, 12, 0.24m, payment, 0), api.Clock.GetUtcNow());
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
        var response = await analyst.PostAsJsonAsync($"/api/v1/demo/loans/{id}/advance", body, Ct);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(1, await PostgresFixture.CreateWorker(api.Services).ProcessBatchAsync(Ct, OutboxKind.LoanDay));
    }

    private static Task<HttpResponseMessage> PayAsync(HttpClient client, Guid id, decimal amount, string? key, string inn = Inn)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/companies/{inn}/loans/{id}/payments") { Content = JsonContent.Create(new { amount }) };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request, Ct);
    }

    [Fact]
    // verifies: J3-R3
    public async Task Story_issued_missed_overdue_paid_default_is_visible_to_client_and_bank()
    {
        await using var api = await ApiAsync();
        var id = await LoanAsync(api);
        using var client = await api.CreateClientForAsync(Inn);
        using var analyst = await StaffAsync(api);

        await AdvanceAsync(api, analyst, id, new { months = 1, behaviour = "MISS" });
        await AdvanceAsync(api, analyst, id, new { days = 10, behaviour = "MISS" });
        var loan = Assert.Single((await client.GetFromJsonAsync<JsonElement>($"/api/v1/companies/{Inn}/loans", Ct)).EnumerateArray());
        Assert.Equal(("OVERDUE", 10), (loan.GetProperty("status").GetString(), loan.GetProperty("daysPastDue").GetInt32()));
        var due = loan.GetProperty("dueNow").GetDecimal();

        var portfolio = await analyst.GetFromJsonAsync<JsonElement>("/api/v1/backoffice/loans?delay=UP_TO_30", Ct);
        Assert.Equal((1_200_000m, 1_200_000m), (portfolio.GetProperty("principal").GetDecimal(), portfolio.GetProperty("overduePrincipal").GetDecimal()));
        Assert.Single(portfolio.GetProperty("loans").EnumerateArray());
        Assert.Empty((await analyst.GetFromJsonAsync<JsonElement>("/api/v1/backoffice/loans?delay=DEFAULT", Ct)).GetProperty("loans").EnumerateArray());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PayAsync(client, id, due, null)).StatusCode);
        var paid = await (await PayAsync(client, id, due, "k1")).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(("ACTIVE", 1), (paid.GetProperty("loan").GetProperty("status").GetString(), paid.GetProperty("loan").GetProperty("paymentsPaid").GetInt32()));
        Assert.Equal(HttpStatusCode.OK, (await PayAsync(client, id, due, "k1")).StatusCode); // двойное нажатие
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PayAsync(client, id, due + 1, "k1")).StatusCode);

        await AdvanceAsync(api, analyst, id, new { months = 6, behaviour = "MISS" });
        var card = await analyst.GetFromJsonAsync<JsonElement>($"/api/v1/backoffice/loans/{id}", Ct);
        Assert.Equal("DEFAULT", card.GetProperty("details").GetProperty("loan").GetProperty("status").GetString());
        Assert.Empty(card.GetProperty("discrepancies").EnumerateArray());
        Assert.Equal(1, (await analyst.GetFromJsonAsync<JsonElement>("/api/v1/backoffice/loans", Ct)).GetProperty("defaults").GetInt32());
    }

    [Fact]
    public async Task Client_sees_only_own_loan_and_nothing_internal()
    {
        await using var api = await ApiAsync();
        var id = await LoanAsync(api);
        using var client = await api.CreateClientForAsync(Inn);
        using var other = await api.CreateClientForAsync("5260913900");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/companies/5260913900/loans/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PayAsync(other, id, 100, "k", "5260913900")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"/api/v1/companies/{Inn}/loans/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync($"/api/v1/companies/{Inn}/loans", Ct)).StatusCode);

        var json = await client.GetStringAsync($"/api/v1/companies/{Inn}/loans/{id}", Ct);
        foreach (var secret in new[] { "\"pd\"", "score", "riskClass", "agentId", "agent-1", "discrepancies", "ADVANCE\"]" })
            Assert.DoesNotContain(secret, json, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/backoffice/loans", Ct)).StatusCode);
    }

    [Fact]
    public async Task F2_time_travel_needs_flag_and_analyst_and_is_independent_of_reset()
    {
        await using (var on = await ApiAsync())
        {
            var id = await LoanAsync(on);
            var path = $"/api/v1/demo/loans/{id}/advance";
            using var client = await on.CreateClientForAsync(Inn);
            using var marketing = await StaffAsync(on, "marketing");
            using var analyst = await StaffAsync(on);
            Assert.Equal(HttpStatusCode.Unauthorized, (await on.CreateClient().PostAsJsonAsync(path, new { months = 1 }, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, new { months = 1 }, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await marketing.PostAsJsonAsync(path, new { months = 1 }, Ct)).StatusCode);
            foreach (var bad in new object[] { new { }, new { days = 1, months = 1 }, new { days = 0 }, new { days = 100_000 }, new { months = 25 } })
                Assert.Equal(HttpStatusCode.UnprocessableEntity, (await analyst.PostAsJsonAsync(path, bad, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await analyst.PostAsJsonAsync($"/api/v1/demo/loans/{Guid.NewGuid()}/advance", new { months = 1 }, Ct)).StatusCode);
            Assert.Contains("ADVANCE", await analyst.GetStringAsync($"/api/v1/backoffice/loans/{id}", Ct), StringComparison.Ordinal);
        }
        await using var off = await ApiAsync(timeTravel: false); // сброс при этом разрешён
        var closed = await LoanAsync(off);
        using var denied = await StaffAsync(off);
        Assert.Equal(HttpStatusCode.NotFound, (await denied.PostAsJsonAsync($"/api/v1/demo/loans/{closed}/advance", new { months = 1 }, Ct)).StatusCode);
        Assert.DoesNotContain("ADVANCE", await denied.GetStringAsync($"/api/v1/backoffice/loans/{closed}", Ct), StringComparison.Ordinal);
    }
}
