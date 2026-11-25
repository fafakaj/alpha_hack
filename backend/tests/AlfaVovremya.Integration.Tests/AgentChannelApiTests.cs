using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AlfaVovremya.Api;
using AlfaVovremya.Application;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.TestKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>Агентский канал на уровне HTTP и PostgreSQL: права ролей, редакции, гонки, вознаграждение, уведомления, демо-данные.</summary>
[Collection(PostgresCollection.Name)]
public sealed class AgentChannelApiTests(PostgresFixture postgres)
{
    private static readonly AgentRef Agent = StubAgentDirectory.Sokolova;
    private static readonly string Coffee = SeedPersonas.Get("coffee").Inn;
    private static readonly string Logistics = SeedPersonas.Get("logistics").Inn;
    private static readonly DraftTerms Express = new(ProductCode.Express, 800_000, 24, "Оборудование", false, false);
    private static readonly object Consents = new { creditBureau = true, personalData = true, taxData = true };
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ApiFactory> ApiAsync(IDictionary<string, string?>? settings = null) =>
        new(await ApiFactory.CreateDatabaseAsync(postgres), settings);

    private static async Task<T> InScopeAsync<T>(ApiFactory api, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static Task<Guid> GrantAsync(ApiFactory api, string inn) => InScopeAsync(api, async s =>
    {
        var service = s.GetRequiredService<AgentMandateService>();
        var mandate = await service.RequestAsync(Agent, inn, MandateRights.All, 90, Ct);
        return (await service.ConfirmAsync(inn, mandate.Id, "Клиент", Ct)).Id;
    });

    private static Task<Guid> DraftAsync(ApiFactory api, string inn, bool send = true) => InScopeAsync(api, async s =>
    {
        var service = s.GetRequiredService<AgentDraftService>();
        var draft = await service.CreateAsync(Agent, inn, Express, null, Ct);
        return send ? (await service.SendAsync(Agent, inn, draft.Id, Ct)).Id : draft.Id;
    });

    private static Task<LoanApplication> EditAsync(ApiFactory api, string inn, Guid id, DraftTerms terms) => InScopeAsync(api, async s =>
    {
        var service = s.GetRequiredService<AgentDraftService>();
        await service.UpdateAsync(Agent, inn, id, terms, Ct);
        return await service.SendAsync(Agent, inn, id, Ct);
    });

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, string inn, Guid id, int revision = 1) =>
        client.PostAsJsonAsync($"/api/v1/companies/{inn}/applications/{id}/confirm", new { consents = Consents, revision }, Ct);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    // ---------- Права ----------

    private static readonly (string Method, string Path)[] ClientMethods =
    [
        ("GET", "mandates"), ("POST", "mandates/{0}/confirm"), ("POST", "mandates/{0}/revoke"),
        ("POST", "applications/{0}/confirm"), ("POST", "applications/{0}/return"),
        ("GET", "notifications"), ("POST", "notifications/{0}/read"), ("POST", "notifications/read"),
    ];

    private static readonly (string Method, string Path)[] AgentMethods =
    [
        ("GET", "me"), ("GET", "tasks"), ("GET", "clients"), ("POST", "mandates"), ("GET", "applications"), ("GET", "commissions"), ("GET", "notifications"),
        ("POST", "clients/{1}/recommendations"), ("POST", "clients/{1}/simulations"), ("POST", "clients/{1}/applications"),
        ("GET", "clients/{1}/applications/{0}"), ("PUT", "clients/{1}/applications/{0}"), ("GET", "clients/{1}/applications/{0}/hint"), ("POST", "clients/{1}/applications/{0}/send"),
        ("POST", "clients/{1}/applications/{0}/documents"), ("POST", "clients/{1}/applications/{0}/cancel"),
    ];

    private static async Task<HttpStatusCode> CallAsync(HttpClient client, string method, string url)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method != "GET") request.Content = JsonContent.Create(new { });
        return (await client.SendAsync(request, Ct)).StatusCode;
    }

    [Fact]
    public async Task Every_new_client_method_is_closed_for_other_roles_and_companies()
    {
        await using var api = await ApiAsync();
        using var anonymous = api.CreateClient();
        using var other = await api.CreateClientForAsync(Logistics);
        using var analyst = api.CreateClient();
        analyst.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await ApiSecurityTests.LoginAsync(analyst));

        foreach (var (method, path) in ClientMethods)
        {
            var url = $"/api/v1/companies/{Coffee}/{string.Format(path, Guid.NewGuid())}";
            Assert.Equal((url, HttpStatusCode.Unauthorized), (url, await CallAsync(anonymous, method, url)));
            Assert.Equal((url, HttpStatusCode.Forbidden), (url, await CallAsync(other, method, url)));
            Assert.Equal((url, HttpStatusCode.Forbidden), (url, await CallAsync(analyst, method, url)));
        }
    }

    [Fact]
    public async Task Agent_stub_is_closed_for_everyone_until_login_is_ready()
    {
        await using var api = await ApiAsync();
        using var anonymous = api.CreateClient();
        using var client = await api.CreateClientForAsync(Coffee);
        using var analyst = api.CreateClient();
        analyst.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await ApiSecurityTests.LoginAsync(analyst));

        foreach (var (method, path) in AgentMethods)
        {
            var url = "/api/v1/agent/" + string.Format(path, Guid.NewGuid(), Coffee);
            Assert.Equal((url, HttpStatusCode.Unauthorized), (url, await CallAsync(anonymous, method, url)));
            Assert.Equal((url, HttpStatusCode.Forbidden), (url, await CallAsync(client, method, url)));
            Assert.Equal((url, HttpStatusCode.Forbidden), (url, await CallAsync(analyst, method, url)));
        }
        Assert.Equal(HttpStatusCode.NotImplemented, await CallAsync(anonymous, "POST", "/api/v1/agent/login"));
    }

    [Fact]
    public async Task Bank_notifications_are_only_for_analyst()
    {
        await using var api = await ApiAsync();
        using var anonymous = api.CreateClient();
        using var client = await api.CreateClientForAsync(Coffee);
        using var marketing = api.CreateClient();
        marketing.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await ApiSecurityTests.LoginAsync(marketing, "marketing"));
        const string url = "/api/v1/backoffice/notifications";
        Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(anonymous, "GET", url));
        Assert.Equal(HttpStatusCode.Forbidden, await CallAsync(client, "GET", url));
        Assert.Equal(HttpStatusCode.Forbidden, await CallAsync(marketing, "GET", url));
    }

    [Fact]
    public async Task Client_cannot_touch_application_or_mandate_of_another_company_by_own_path()
    {
        await using var api = await ApiAsync();
        var mandate = await GrantAsync(api, Coffee);
        var id = await DraftAsync(api, Coffee);
        using var other = await api.CreateClientForAsync(Logistics);
        Assert.Equal(HttpStatusCode.NotFound, (await ConfirmAsync(other, Logistics, id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await CallAsync(other, "POST", $"/api/v1/companies/{Logistics}/mandates/{mandate}/revoke"));
    }

    // ---------- Сценарий клиента ----------

    [Fact]
    public async Task Client_confirms_access_then_application_and_bank_sees_agent_channel()
    {
        await using var api = await ApiAsync();
        var pending = await InScopeAsync(api, s => s.GetRequiredService<AgentMandateService>().RequestAsync(Agent, Coffee, MandateRights.All, 30, Ct));
        using var client = await api.CreateClientForAsync(Coffee);

        var listed = (await JsonAsync(await client.GetAsync($"/api/v1/companies/{Coffee}/mandates", Ct)))[0];
        Assert.Equal("PENDING", listed.GetProperty("status").GetString());
        Assert.Equal(3, listed.GetProperty("rights").GetArrayLength());
        Assert.True(listed.GetProperty("agentReceivesCommission").GetBoolean());
        var confirmed = await JsonAsync(await client.PostAsync($"/api/v1/companies/{Coffee}/mandates/{pending.Id}/confirm", null, Ct));
        Assert.Equal("ACTIVE", confirmed.GetProperty("status").GetString());

        var id = await DraftAsync(api, Coffee);
        var sent = await JsonAsync(await client.GetAsync($"/api/v1/companies/{Coffee}/applications/{id}", Ct));
        Assert.Equal(("AWAITING_CLIENT", 1), (sent.GetProperty("status").GetString(), sent.GetProperty("agent").GetProperty("revision").GetInt32()));
        Assert.Equal("AGENT", sent.GetProperty("history")[0].GetProperty("role").GetString());
        Assert.False(sent.GetProperty("history")[0].TryGetProperty("actorId", out _)); // внутренние идентификаторы клиенту не отдаём

        // До подтверждения банк заявку не видит: ни в очереди, ни по прямой ссылке, ни в метриках
        using var analyst = api.CreateClient();
        analyst.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await ApiSecurityTests.LoginAsync(analyst));
        Assert.Equal(0, (await JsonAsync(await analyst.GetAsync("/api/v1/backoffice/applications", Ct))).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await analyst.GetAsync($"/api/v1/backoffice/applications/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await analyst.GetAsync($"/api/v1/backoffice/applications/{id}/copilot", Ct)).StatusCode);

        var submitted = await JsonAsync(await ConfirmAsync(client, Coffee, id));
        Assert.Equal("SUBMITTED", submitted.GetProperty("status").GetString());

        Assert.Equal("CONFIRM_DRAFT", sent.GetProperty("nextStep").GetProperty("action").GetString());
        Assert.Equal("BANK", submitted.GetProperty("nextStep").GetProperty("turn").GetString());
        Assert.Equal(1, (await JsonAsync(await analyst.GetAsync("/api/v1/backoffice/applications", Ct))).GetArrayLength());
        var channel = (await JsonAsync(await analyst.GetAsync("/api/v1/backoffice/metrics", Ct))).GetProperty("agentChannel");
        Assert.Equal((1, 1), (channel.GetProperty("total").GetProperty("sent").GetInt32(), channel.GetProperty("agents")[0].GetProperty("confirmed").GetInt32()));
        var card = (await JsonAsync(await analyst.GetAsync($"/api/v1/backoffice/applications/{id}", Ct))).GetProperty("application");
        Assert.Equal("AGENT", card.GetProperty("channel").GetString());
        Assert.Equal(Agent.Name, card.GetProperty("agent").GetProperty("name").GetString());
        Assert.Equal(Agent.Id, card.GetProperty("history")[0].GetProperty("actorId").GetString());
        // Подтверждение поставило шаг конвейера в очередь в той же транзакции
        Assert.Equal(1, await InScopeAsync(api, s => s.GetRequiredService<AppDbContext>().Outbox.CountAsync(m => m.SubjectId == id && m.Kind == AlfaVovremya.Application.Pipeline.OutboxKind.Pipeline, Ct)));
    }

    [Fact]
    public async Task Stale_revision_is_409_missing_consents_422_hidden_draft_404()
    {
        await using var api = await ApiAsync();
        await GrantAsync(api, Coffee);
        var id = await DraftAsync(api, Coffee);
        using var client = await api.CreateClientForAsync(Coffee);

        await EditAsync(api, Coffee, id, Express with { Amount = 3_000_000 });
        Assert.Equal(HttpStatusCode.Conflict, (await ConfirmAsync(client, Coffee, id, 1)).StatusCode);
        var partial = await client.PostAsJsonAsync($"/api/v1/companies/{Coffee}/applications/{id}/confirm",
            new { consents = new { creditBureau = true, personalData = true, taxData = false }, revision = 2 }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, partial.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync($"/api/v1/companies/{Coffee}/applications/{id}/confirm", new { revision = 2 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync($"/api/v1/companies/{Coffee}/applications/{id}/return", new { comment = "", revision = 2 }, Ct)).StatusCode);
        Assert.Equal(3_000_000, (await JsonAsync(await ConfirmAsync(client, Coffee, id, 2))).GetProperty("amount").GetDecimal());
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(client, Coffee, id, 2)).StatusCode); // двойной клик

        var hidden = await DraftAsync(api, Coffee, send: false);
        Assert.Equal(HttpStatusCode.NotFound, (await ConfirmAsync(client, Coffee, hidden)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await CallAsync(client, "POST", $"/api/v1/companies/{Coffee}/applications/{hidden}/cancel"));
    }

    [Fact]
    public async Task Agent_edit_and_client_confirmation_at_once_cannot_both_win()
    {
        await using var api = await ApiAsync();
        await GrantAsync(api, Coffee);
        var id = await DraftAsync(api, Coffee);
        await using var clientScope = api.Services.CreateAsyncScope();
        await using var agentScope = api.Services.CreateAsyncScope();
        // Обе стороны прочитали одну версию
        var forClient = clientScope.ServiceProvider.GetRequiredService<ILoanApplicationRepository>();
        var seen = (await forClient.FindAsync(id, Ct))!;
        await agentScope.ServiceProvider.GetRequiredService<AgentDraftService>().UpdateAsync(Agent, Coffee, id, Express with { Amount = 3_000_000 }, Ct);

        seen.ConfirmByClient(new ConsentSet(true, true, true), 1, "Клиент", api.Clock.GetUtcNow());
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => forClient.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task Several_confirmations_at_once_submit_one_application_per_product()
    {
        await using var api = await ApiAsync();
        await GrantAsync(api, Coffee);
        var first = await DraftAsync(api, Coffee);
        var second = await DraftAsync(api, Coffee); // два черновика на один продукт — можно
        using var client = await api.CreateClientForAsync(Coffee);

        var results = await Task.WhenAll(ConfirmAsync(client, Coffee, first), ConfirmAsync(client, Coffee, second));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Agent_view_hides_client_data()
    {
        await using var services = postgres.CreateServices(new FixedTimeProvider());
        await postgres.ResetAsync();
        var id = await OutboxWorkerTests.SubmitAsync(services, "construction", ProductCode.Express, 3_000_000, 24);
        var worker = PostgresFixture.CreateWorker(services);
        for (var i = 0; i < 20; i++)
            foreach (var message in await worker.LeaseAsync(Ct)) await worker.ProcessAsync(message, Ct);
        var application = await OutboxWorkerTests.LoadAsync(services, id);
        Assert.Equal(ApplicationStatus.Rejected, application.Status);

        var dto = ApplicationDto.ForAgent(application);
        Assert.Empty(dto.Checks);
        Assert.Equal((0, 0, 0), (dto.Decision!.Reasons.Count, dto.Decision.StopFactors.Count, dto.Decision.Advice.Count));
        Assert.Null(dto.Decision.Score);
        Assert.Null(dto.Decision.Pd);
        Assert.All(dto.History, h => Assert.Null(h.ActorId));
        Assert.Null(dto.History.Single(h => h.To == ApplicationStatus.Rejected).Note);
        Assert.NotEmpty(ApplicationDto.ForClient(application).Decision!.StopFactors); // клиент причины видит
    }

    // ---------- Вознаграждение и уведомления ----------

    [Fact]
    public async Task Commission_is_accrued_once_after_disbursement()
    {
        await using var services = postgres.CreateServices(new FixedTimeProvider());
        await postgres.ResetAsync();
        async Task<T> Do<T>(Func<IServiceProvider, Task<T>> action)
        {
            await using var scope = services.CreateAsyncScope();
            return await action(scope.ServiceProvider);
        }
        var id = await Do(async s =>
        {
            var mandates = s.GetRequiredService<AgentMandateService>();
            var m = await mandates.RequestAsync(Agent, Coffee, MandateRights.All, 90, Ct);
            await mandates.ConfirmAsync(Coffee, m.Id, "Клиент", Ct);
            var drafts = s.GetRequiredService<AgentDraftService>();
            var draft = await drafts.CreateAsync(Agent, Coffee, Express, null, Ct);
            await drafts.SendAsync(Agent, Coffee, draft.Id, Ct);
            await s.GetRequiredService<LoanApplicationService>().ConfirmDraftAsync(Coffee, draft.Id, new ConsentSet(true, true, true), 1, "Клиент", Ct);
            return draft.Id;
        });
        var worker = PostgresFixture.CreateWorker(services);
        async Task RunAsync()
        {
            for (var i = 0; i < 20; i++)
            {
                var leased = await worker.LeaseAsync(Ct);
                if (leased.Count == 0) return;
                foreach (var message in leased) await worker.ProcessAsync(message, Ct);
            }
        }
        await RunAsync();
        Assert.Equal(ApplicationStatus.Approved, (await OutboxWorkerTests.LoadAsync(services, id)).Status);
        Assert.Empty(await Do(s => s.GetRequiredService<AgentDraftService>().CommissionsAsync(Agent, Ct)));

        await Do(s => s.GetRequiredService<LoanApplicationService>().AcceptOfferAsync(id, "Клиент", Ct));
        await Do(s => s.GetRequiredService<LoanApplicationService>().SignAsync(id, "Клиент", Ct));
        await RunAsync();
        // Повтор того же шага выдачи (аренда истекла, перезапуск): вознаграждение по-прежнему одно
        await Do(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            db.Outbox.Add(new OutboxMessage { SubjectId = id, Step = "Signing", CreatedAt = DateTimeOffset.UtcNow, AvailableAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
            return await db.SaveChangesAsync(Ct);
        });
        await RunAsync();

        var commission = Assert.Single(await Do(s => s.GetRequiredService<AgentDraftService>().CommissionsAsync(Agent, Ct)));
        Assert.Equal((id, 800_000m, 4_000m), (commission.ApplicationId, commission.BaseAmount, commission.Amount));
        var titles = await Do(s => s.GetRequiredService<AppDbContext>().Notifications.Where(n => n.RecipientId == Agent.Id).Select(n => n.Title).ToListAsync(Ct));
        Assert.Equal(["Клиент подтвердил доступ", "Клиент подтвердил заявку", "Кредит одобрен", "Кредит выдан"], titles.Order(Comparer<string>.Create((a, b) => Order(a) - Order(b))));
        static int Order(string t) => Array.IndexOf(["Клиент подтвердил доступ", "Клиент подтвердил заявку", "Кредит одобрен", "Кредит выдан"], t);
    }

    [Fact]
    public async Task Notifications_are_written_on_events_and_read_only_by_recipient()
    {
        await using var api = await ApiAsync();
        await GrantAsync(api, Coffee);
        await DraftAsync(api, Coffee);
        using var client = await api.CreateClientForAsync(Coffee);
        using var other = await api.CreateClientForAsync(Logistics);
        var url = $"/api/v1/companies/{Coffee}/notifications";

        var list = await JsonAsync(await client.GetAsync(url, Ct));
        Assert.Equal(2, list.GetProperty("unread").GetInt32()); // запрос доступа и заявка на подтверждение
        var id = list.GetProperty("items")[0].GetProperty("id").GetGuid();
        Assert.Equal(0, (await JsonAsync(await other.GetAsync($"/api/v1/companies/{Logistics}/notifications", Ct))).GetProperty("unread").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, await CallAsync(other, "POST", $"/api/v1/companies/{Logistics}/notifications/{id}/read"));

        Assert.Equal(HttpStatusCode.NoContent, await CallAsync(client, "POST", $"{url}/{id}/read"));
        Assert.Equal(1, (await JsonAsync(await client.GetAsync(url + "?unread=true", Ct))).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, await CallAsync(client, "POST", $"{url}/read"));
        Assert.Equal(0, (await JsonAsync(await client.GetAsync(url, Ct))).GetProperty("unread").GetInt32());
    }

    [Fact]
    public async Task Two_access_requests_at_once_leave_one_open()
    {
        await using var api = await ApiAsync();
        _ = api.Services; // миграции
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => InScopeAsync(api, async s =>
        {
            try
            {
                return (await s.GetRequiredService<AgentMandateService>().RequestAsync(Agent, Coffee, MandateRights.All, 90, Ct)).Id;
            }
            catch (DuplicateRequestException)
            {
                return Guid.Empty;
            }
        })));
        Assert.Single(results.Where(r => r != Guid.Empty).Distinct());
        Assert.Equal(1, await InScopeAsync(api, s => s.GetRequiredService<AppDbContext>().AgentMandates.CountAsync(Ct)));
    }

    // ---------- Демо-данные ----------

    [Fact]
    public async Task Demo_reset_restores_agents_and_applications_at_different_stages_and_seeding_is_idempotent()
    {
        await using var api = await ApiAsync(new Dictionary<string, string?> { ["Demo:AllowReset"] = "true" });
        using var http = api.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, await CallAsync(http, "POST", "/api/v1/demo/reset"));
        var before = await SnapshotAsync(api);
        Assert.Contains((Logistics, ApplicationStatus.AwaitingClient), before.Applications);
        Assert.Contains((Logistics, ApplicationStatus.Draft), before.Applications);
        Assert.Contains((Coffee, ApplicationStatus.Draft), before.Applications);
        Assert.Contains((SeedPersonas.Get("factory").Inn, ApplicationStatus.Submitted), before.Applications);
        Assert.Equal([MandateStatus.Pending, MandateStatus.Active, MandateStatus.Revoked], before.Mandates.Distinct().Order());

        await InScopeAsync(api, async s => { await s.GetRequiredService<DemoData>().SeedAsync(Ct); return 0; }); // перезапуск API
        Assert.Equal(before.Applications, (await SnapshotAsync(api)).Applications);

        // На демо клиент отозвал доступ и отклонил заявку: перезапуск ничего не возвращает и не падает
        using var client = await api.CreateClientForAsync(Logistics);
        var mandate = (await JsonAsync(await client.GetAsync($"/api/v1/companies/{Logistics}/mandates", Ct)))[0].GetProperty("id").GetGuid();
        await CallAsync(client, "POST", $"/api/v1/companies/{Logistics}/mandates/{mandate}/revoke");
        await InScopeAsync(api, async s => { await s.GetRequiredService<DemoData>().SeedAsync(Ct); return 0; });
        Assert.DoesNotContain((Logistics, ApplicationStatus.AwaitingClient), (await SnapshotAsync(api)).Applications);

        Assert.Equal(HttpStatusCode.NoContent, await CallAsync(http, "POST", "/api/v1/demo/reset"));
        Assert.Equal(before.Applications, (await SnapshotAsync(api)).Applications);
    }

    private static Task<(List<(string, ApplicationStatus)> Applications, List<MandateStatus> Mandates)> SnapshotAsync(ApiFactory api) => InScopeAsync(api, async s =>
    {
        var db = s.GetRequiredService<AppDbContext>();
        var applications = await db.Applications.AsNoTracking().ToListAsync(Ct);
        var mandates = await db.AgentMandates.AsNoTracking().ToListAsync(Ct);
        return (applications.Select(a => (a.CompanyInn, a.Status)).OrderBy(x => x.CompanyInn).ThenBy(x => x.Status).ToList(), mandates.Select(m => m.Status).ToList());
    });
}
