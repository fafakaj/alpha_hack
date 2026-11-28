using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>ИИ-ассистент через API на настоящем PostgreSQL: досье из сообщения, обещанный возврат, начисление возврата за транш.</summary>
[Collection(PostgresCollection.Name)]
public sealed class AiAgentApiTests(PostgresFixture postgres)
{
    private const string Coffee = "165552601875";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> SayAsync(HttpClient client, Guid draft, string message)
    {
        var form = new MultipartFormDataContent { { new StringContent(message), "message" } };
        var response = await client.PostAsync($"/api/v1/companies/{Coffee}/ai-agent/dossiers/{draft}/messages", form, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return JsonDocument.Parse(text).RootElement;
    }

    [Fact]
    public async Task Dossier_from_a_message_promises_cashback_and_each_disbursed_tranche_accrues_it()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var client = await api.CreateClientForAsync(Coffee);
        var id = Guid.NewGuid();

        var reply = await SayAsync(client, id, "Нужно 600 тыс на новое оборудование на 12 месяцев");
        Assert.True(reply.GetProperty("ready").GetBoolean(), reply.ToString());
        var draft = reply.GetProperty("draft");
        Assert.Equal(id, draft.GetProperty("id").GetGuid());
        Assert.Equal(0.005m, draft.GetProperty("cashbackRate").GetDecimal());
        Assert.Equal(3_000m, draft.GetProperty("cashbackExpected").GetDecimal());
        Assert.Equal(3_000m, reply.GetProperty("cashback").GetProperty("expected").GetDecimal());

        // Досье видно и после перезагрузки страницы; в общем списке заявок — как черновик клиента
        var reloaded = await client.GetFromJsonAsync<JsonElement>($"/api/v1/companies/{Coffee}/ai-agent/dossiers/{id}", Ct);
        Assert.True(reloaded.GetProperty("ready").GetBoolean());
        var overview = await client.GetFromJsonAsync<JsonElement>($"/api/v1/companies/{Coffee}/ai-agent", Ct);
        Assert.Equal(0.005m, overview.GetProperty("promo").GetProperty("rate").GetDecimal());
        Assert.Empty(overview.GetProperty("applications").EnumerateArray()); // черновик ещё не в банке

        // Выдача частями: возврат за каждый транш — в той же транзакции, что и выдача, как вознаграждение агента
        PlannedTranche[] plan = [new(1, 1_200_000, 0, "Кофемашина", "Договор"), new(2, 800_000, 3, "Монтаж", "Акт")];
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var offer = DecisionEngine.MakeOffer(ProductCatalog.Get(ProductCode.Secured), 2_000_000, 60, 0.21m) with { Tranches = plan };
            db.Loans.Add(Loan.Open(id, Coffee, ProductCode.Secured, null, offer, api.Clock.GetUtcNow()));
            await db.SaveChangesAsync(Ct);
        }
        Guid loanId;
        await using (var scope = api.Services.CreateAsyncScope())
            loanId = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Loans.SingleAsync(l => l.ApplicationId == id, Ct)).Id;
        var mine = $"/api/v1/companies/{Coffee}/loans/{loanId}";
        foreach (var (no, kind) in new[] { (1, "USAGE_PROOF"), (2, "BASIS") })
        {
            var uploaded = await UploadAsync(client, $"{mine}/tranches/{no}/documents", kind);
            Assert.True(uploaded.StatusCode == HttpStatusCode.OK, await uploaded.Content.ReadAsStringAsync(Ct));
        }
        var requested = await client.PostAsJsonAsync(mine + "/tranches/2/request", new { }, Ct);
        Assert.True(requested.StatusCode == HttpStatusCode.OK, await requested.Content.ReadAsStringAsync(Ct));
        using var analyst = await StaffAsync(api);
        var decided = await analyst.PostAsJsonAsync($"/api/v1/backoffice/loans/{loanId}/tranches/2/decision", new { verdict = "APPROVE" }, Ct);
        Assert.True(decided.StatusCode == HttpStatusCode.OK, await decided.Content.ReadAsStringAsync(Ct));

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var cashback = Assert.Single(await db.ClientCashbacks.ToListAsync(Ct));
            Assert.Equal((id, Coffee, 2, 4_000m), (cashback.ApplicationId, cashback.CompanyInn, cashback.TrancheNo, cashback.Amount));
            Assert.Empty(await db.AgentCommissions.ToListAsync(Ct)); // агента нет — и вознаграждения нет
        }
        overview = await client.GetFromJsonAsync<JsonElement>($"/api/v1/companies/{Coffee}/ai-agent", Ct);
        Assert.Equal(4_000m, overview.GetProperty("cashbackTotal").GetDecimal());
    }

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, string path, string kind)
    {
        var file = new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-1.4 test"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        return client.PostAsync(path, new MultipartFormDataContent { { file, "file", "akt.pdf" }, { new StringContent(kind), "kind" } }, Ct);
    }

    private static async Task<HttpClient> StaffAsync(ApiFactory api)
    {
        var client = api.CreateClient();
        var token = await (await client.PostAsJsonAsync("/api/v1/backoffice/login", new { login = "analyst", password = "test-pass" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        client.DefaultRequestHeaders.Authorization = new("Bearer", token.GetProperty("accessToken").GetString());
        return client;
    }
}
