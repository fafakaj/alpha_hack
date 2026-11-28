using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AlfaVovremya.Api;
using AlfaVovremya.Application;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Notifications;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Offers;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Pipeline;
using AlfaVovremya.TestKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>Агентский канал на уровне HTTP и PostgreSQL: права ролей, редакции, гонки, вознаграждение, уведомления, демо-данные.</summary>
[Collection(PostgresCollection.Name)]
public sealed class AgentChannelApiTests(PostgresFixture postgres)
{
    [Theory]
    [InlineData("Аликевич", "LOWER_VALUATION", "Владелец оценил оборудование в 100 млн ₽. Оценка банка в десять раз ниже.")]
    [InlineData("Кучеренко", "COVERAGE_SHORTFALL", "По кредиту на приобретение земли, здания и ремонт недостаёт почти 60% обеспечения.")]
    [InlineData("Голубин (контроль)", "COVERAGE_SHORTFALL", "Для закупки оборудования нужно 15 млн ₽. Под предложенное оборудование банк мог дать не более 7,5 млн ₽.")]
    [InlineData("Саутин (контроль)", "COVERAGE_SHORTFALL", "У предприятия не хватало залоговых активов для получения кредита.")]
    public async Task Published_collateral_case_reaches_agent_card_and_hint(string company, string kind, string evidence)
    {
        await using var api = await ApiAsync();
        var id = await AtBankReviewAsync(api);
        using var agent = await AgentClientAsync(api, "sokolova");
        using var analyst = await StaffClientAsync(api, "analyst");
        var path = $"/api/v1/agent/clients/{Coffee}/applications/{id}";
        var writePath = $"/api/v1/backoffice/applications/{id}/collateral-review";
        var input = new { kind, evidence };
        var before = await JsonAsync(await agent.GetAsync(path + "/hint", Ct));
        TestContext.Current.TestOutputHelper?.WriteLine($"{company}. До записи: {before.GetProperty("points")[0].GetString()}");
        await JsonAsync(await analyst.PostAsJsonAsync(writePath, input, Ct));
        var card = await JsonAsync(await agent.GetAsync(path, Ct));
        var step = card.GetProperty("nextStep");
        var reply = await JsonAsync(await agent.GetAsync(path + "/hint", Ct));
        var points = reply.GetProperty("points");
        var hint = step.GetProperty("hint").GetString()!;
        TestContext.Current.TestOutputHelper?.WriteLine($"{company}. {step.GetProperty("turn")}. {points[0].GetString()}");
        Assert.Equal("BANK", step.GetProperty("turn").GetString());
        Assert.Contains(hint, points[0].GetString());
        Assert.Contains(evidence, hint);
        Assert.Single(hint, c => c == '?');
        if (kind == "LOWER_VALUATION")
        {
            Assert.Contains("дополнительное обеспечение", hint);
            Assert.DoesNotContain("90 млн", hint);
        }
        else
        {
            Assert.Contains("регионального гарантийного фонда", hint);
            Assert.Contains("провер", hint, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PostAsJsonAsync(writePath, input, Ct)).StatusCode);
        // Технические инварианты, не продолжение исторической сделки.
        await JsonAsync(await analyst.PostAsJsonAsync(writePath, input, Ct));
        var history = (await JsonAsync(await agent.GetAsync(path, Ct))).GetProperty("history");
        Assert.Single(history.EnumerateArray(), row => row.TryGetProperty("collateralFinding", out _));
        using var other = await AgentClientAsync(api, "demin");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path + "/hint", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await analyst.PostAsJsonAsync(writePath, new { evidence }, Ct)).StatusCode);
        await JsonAsync(await analyst.PostAsJsonAsync(writePath, new { kind = "RESOLVED", evidence = "Вопрос закрыт." }, Ct));
        var resolved = await JsonAsync(await agent.GetAsync(path + "/hint", Ct));
        Assert.Equal(before.GetProperty("points")[0].GetString(), resolved.GetProperty("points")[0].GetString());
        await JsonAsync(await analyst.PostAsJsonAsync(writePath, input, Ct));
        await InScopeAsync(api, s => s.GetRequiredService<LoanApplicationService>().CancelAsync(id, "Клиент", Ct));
        var closed = await JsonAsync(await agent.GetAsync(path, Ct));
        Assert.Equal("NOBODY", closed.GetProperty("nextStep").GetProperty("turn").GetString());
        Assert.DoesNotContain(evidence, closed.GetProperty("nextStep").GetProperty("hint").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await analyst.PostAsJsonAsync(writePath, input, Ct)).StatusCode);
    }

    [Fact]
    public async Task Published_SibRemStroy_before_the_banks_suggestion_has_no_confirmed_shortfall()
    {
        // В. Друзенко сообщил, что под поручительство банк мог увеличить сумму.
        // В источнике нет предшествующего подтверждения банком нехватки обеспечения.
        await using var api = await ApiAsync();
        var id = await AtBankReviewAsync(api);
        using var agent = await AgentClientAsync(api, "sokolova");
        var path = $"/api/v1/agent/clients/{Coffee}/applications/{id}";
        var card = await JsonAsync(await agent.GetAsync(path, Ct));
        var hint = (await JsonAsync(await agent.GetAsync(path + "/hint", Ct))).GetProperty("points")[0].GetString();
        TestContext.Current.TestOutputHelper?.WriteLine($"СибРемСтрой (контроль). Без подтверждения нехватки. {hint}");
        Assert.Equal("BANK", card.GetProperty("nextStep").GetProperty("turn").GetString());
        Assert.DoesNotContain("подтвердил нехватку", hint);
        Assert.DoesNotContain("гарантийного фонда", hint);
    }

    [Theory]
    [InlineData("СибРемСтрой", "С поручительством фонда они смогут мне выдать сумму побольше", "CLIENT", "Вам хватает", "LARGER_AMOUNT")]
    [InlineData("Контракт, Финополия", "При получении положительного решения по сумме, которая превышала первоначальный запрос", "CLIENT", "Вам хватает", "LARGER_AMOUNT")]
    [InlineData("Лига роботов, 16 июня", "Проверяла служба безопасности банка. От нас в этот период ничего не требовалось.", "BANK", "Дождитесь результата", "AWAIT_BANK")]
    [InlineData("Кучеренко", "Однако почти 60% обеспечения по кредиту предпринимателю не хватило.", "BANK", "примет ли банк", "COVERAGE_SHORTFALL")]
    [InlineData("Аликевич", "Но банк оценил залог в 10 раз дешевле", "BANK", "требуется ли дополнительное обеспечение", "LOWER_VALUATION")]
    [InlineData("Ответ Альфа-Банка по обращению 13299186", "Мы всё проверили — заявку на кредит от 22 июня отклонили.", "AGENT", "Сверьте", "CLARIFY_MESSAGE")]
    [InlineData("Ответ Т-Банка по обращению 740531", "Рекомендую подгрузить по возможности выписки, так как без подтверждения оборотов заявка с большей вероятностью пойдет в отказ.", "AGENT", "Какой период должна покрывать выписка", "OPTIONAL_STATEMENT")]
    [InlineData("Ответ по обращению ИП к Яндекс Банку 1075949", "Пожалуйста, ожидайте ответа в чате поддержки", "BANK", "Дождитесь результата", "AWAIT_BANK")]
    [InlineData("Оборотный кредит, отзыв 14937374", "У меня три расчетных счета, я загрузил на сайт тинькофф выписки со всех трех.", "AGENT", "Есть ли подтверждение банка о получении по этой заявке?", "CLARIFY_MESSAGE")]
    [InlineData("Ozon Банк, свидетельство на Клерке", "Я подала на их сайте заявку, приложила свой паспорт и выписку по счету из другого банка, в котором обслуживаюсь постоянно.", "AGENT", "Есть ли подтверждение банка о получении по этой заявке?", "CLARIFY_MESSAGE")]
    [InlineData("Обещание по звонку ИП 1075949", "в течение 2х часов в личном кабинете появится информация,если возникнут проблемы пишите в поддержку!", "AGENT", "Когда именно был разговор?", "CLARIFY_MESSAGE")]
    [InlineData("Бинхартс, несколько заявителей", "было подано несколько заявок на кредит: две на ИП и одна на ООО.", "AGENT", "Какой номер заявки и какого заявителя указал банк?", "CLARIFY_MESSAGE")]
    [InlineData("Совкомбанк 11241246", "Из колл центра позвонили почти сразу, запросили выписку", "AGENT", "Проверить запрошенную выписку", "REQUIRED_STATEMENT")]
    [InlineData("Альфа-Банк 559971", "все документы подписали, заявка ушла на рассмотрение.", "BANK", "Дождитесь результата", "AWAIT_BANK")]
    [InlineData("Звонок по бизнес-кредиту 773770", "до конца рабочего дня мне обязательно позвонят", "AGENT", "В какой день банк последний раз обещал позвонить?", "CLARIFY_MESSAGE")]
    public async Task Published_bank_message_without_a_manual_label(string source, string evidence, string turn, string action, string finding)
    {
        await using var api = await ApiAsync();
        var id = await AtBankReviewAsync(api);
        using var analyst = await StaffClientAsync(api, "analyst");
        using var agent = await AgentClientAsync(api, "sokolova");
        var path = $"/api/v1/agent/clients/{Coffee}/applications/{id}";
        await JsonAsync(await analyst.PostAsJsonAsync($"/api/v1/backoffice/applications/{id}/collateral-review",
            new { kind = (string?)null, evidence }, Ct));
        var card = await JsonAsync(await agent.GetAsync(path, Ct));
        var recorded = card.GetProperty("history").EnumerateArray().Single(e => e.TryGetProperty("collateralFinding", out _));
        var reply = (await JsonAsync(await agent.GetAsync(path + "/hint", Ct))).GetProperty("points")[0].GetString()!;
        var step = card.GetProperty("nextStep");
        TestContext.Current.TestOutputHelper?.WriteLine($"{source} | {evidence} | {step.GetProperty("turn")} | {reply}");
        if (finding is "REQUIRED_STATEMENT" or "AWAIT_BANK")
        {
            var tasks = await JsonAsync(await agent.GetAsync("/api/v1/agent/tasks", Ct));
            var listed = tasks.EnumerateArray().Any(t => t.GetProperty("application").GetProperty("id").GetGuid() == id);
            Assert.Equal(finding == "REQUIRED_STATEMENT", listed);
        }
        Assert.Equal(finding, recorded.GetProperty("collateralFinding").GetString());
        Assert.Equal(evidence, recorded.GetProperty("note").GetString());
        Assert.Equal(turn, step.GetProperty("turn").GetString());
        Assert.Contains(action, reply);
        if (turn == "CLIENT") Assert.Contains("Если хватает, завершите", reply);
        else if (finding == "AWAIT_BANK") Assert.DoesNotContain("Спросите клиента", reply);
    }

    [Fact]
    public async Task Statement_receipt_applies_only_to_the_selected_file_in_this_application()
    {
        await using var api = await ApiAsync();
        var id = await AtBankReviewAsync(api);
        using var agent = await AgentClientAsync(api, "sokolova");
        using var analyst = await StaffClientAsync(api, "analyst");
        var bankPath = $"/api/v1/backoffice/applications/{id}";
        var agentPath = $"/api/v1/agent/clients/{Coffee}/applications/{id}";
        var persona = SeedPersonas.Get("coffee");
        var bytes = DemoStatement.Build(persona.Registration, persona.Account, DateOnly.FromDateTime(api.Clock.Now.Date));
        async Task<Guid> UploadAsync(string filename)
        {
            var application = await InScopeAsync(api, s => s.GetRequiredService<LoanApplicationService>().UploadDocumentAsync(
                id, new UploadedFile(filename, "text/plain", bytes, DocumentKind.BankStatement), "Клиент", Ct));
            return application.Documents.Single(d => d.FileName == filename).Id;
        }
        async Task<string> HintAsync() => (await JsonAsync(await agent.GetAsync(agentPath + "/hint", Ct))).GetProperty("points")[0].GetString()!;
        async Task AskAsync(string evidence) => await JsonAsync(await analyst.PostAsJsonAsync(bankPath + "/collateral-review",
            new { kind = "OPTIONAL_STATEMENT", evidence }, Ct));

        var first = await UploadAsync("statement-first.txt");
        api.Clock.Now = api.Clock.Now.AddMinutes(1);
        var second = await UploadAsync("statement-second.txt");
        Assert.NotEqual(first, second);
        await AskAsync("Выписка по счёту за период с 01.04.2026 по 30.09.2026");
        var uploaded = await HintAsync();
        Assert.Contains(first.ToString(), uploaded);
        Assert.Contains(second.ToString(), uploaded);
        Assert.Contains("01.04.2026–30.09.2026", uploaded);
        Assert.Contains("Подтвердил ли банк получение", uploaded);
        var path = bankPath + $"/documents/{first}/receipt";
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PostAsync(path, null, Ct)).StatusCode);
        await JsonAsync(await analyst.PostAsync(path, null, Ct));
        await JsonAsync(await analyst.PostAsync(path, null, Ct));
        var card = await JsonAsync(await agent.GetAsync(agentPath, Ct));
        var files = card.GetProperty("documents").EnumerateArray().ToList();
        Assert.True(files.Single(d => d.GetProperty("id").GetGuid() == first).TryGetProperty("bankReceivedAt", out _));
        Assert.False(files.Single(d => d.GetProperty("id").GetGuid() == second).TryGetProperty("bankReceivedAt", out _));
        Assert.Single(card.GetProperty("history").EnumerateArray(), e => e.TryGetProperty("note", out var note) && note.GetString()!.Contains("Подтверждено получение файла"));
        Assert.Contains("Период запроса покрыт файлом с подтверждением", await HintAsync());
        await AskAsync("Выписка по счёту за период с 01.01.2026 по 30.09.2026");
        Assert.Contains("Покрытие всего периода одним файлом с подтверждением не установлено", await HintAsync());

        // Новая просьба требует своей сверки. Подтверждение первого файла было до нового запроса.
        api.Clock.Now = api.Clock.Now.AddMinutes(1);
        var account = "40802810" + Coffee.PadLeft(12, '0');
        await JsonAsync(await analyst.PostAsJsonAsync(bankPath + "/collateral-review", new { kind = (string?)null,
            evidence = $"Пришлите выписку по счёту {account} за период с 01.04.2026 по 30.09.2026" }, Ct));
        Assert.Contains("Проверить запрошенную выписку", await HintAsync());
        api.Clock.Now = api.Clock.Now.AddMinutes(1);
        await JsonAsync(await analyst.PostAsync(bankPath + $"/documents/{second}/receipt", null, Ct));
        Assert.Contains("Дождитесь результата рассмотрения", await HintAsync());
        var tasks = await JsonAsync(await agent.GetAsync("/api/v1/agent/tasks", Ct));
        Assert.DoesNotContain(tasks.EnumerateArray(), t => t.GetProperty("application").GetProperty("id").GetGuid() == id);

        var another = await DraftAsync(api, Coffee, false);
        var wrong = await analyst.PostAsync($"/api/v1/backoffice/applications/{another}/documents/{first}/receipt", null, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
    }

    [Fact]
    public async Task Published_two_hour_promise_changes_task_at_noon_and_stays_with_its_application()
    {
        await using var api = await ApiAsync();
        var callTime = new DateTimeOffset(2026, 6, 26, 10, 0, 0, TimeSpan.FromHours(3));
        api.Clock.Now = callTime;
        var id = await AtBankReviewAsync(api);
        var sibling = await DraftAsync(api, Coffee, false);
        using var agent = await AgentClientAsync(api, "sokolova");
        using var rival = await AgentClientAsync(api, "demin");
        using var client = await api.CreateClientForAsync(Coffee);
        using var staff = await StaffClientAsync(api, "analyst");
        var path = $"/api/v1/agent/clients/{Coffee}/applications/{id}";
        var bank = $"/api/v1/backoffice/applications/{id}/collateral-review";
        var agreed = new ContactAgreement(Turn.Bank, "личный кабинет", "В течение двух часов появится информация по заявке",
            callTime.AddHours(2), null);
        async Task<JsonElement> Card() => await JsonAsync(await agent.GetAsync(path, Ct));
        async Task<HttpResponseMessage> Save(ContactAgreement? agreement, JsonElement card) =>
            await agent.PutAsJsonAsync(path + "/contact", new { agreement, expectedUpdate = card.GetProperty("updatedAt").GetString() }, Ct);
        async Task<string> Step() => (await Card()).GetProperty("nextStep").GetProperty("hint").GetString()!;

        var initial = await Card();
        var written = await JsonAsync(await Save(agreed, initial));
        Assert.Equal("BANK", written.GetProperty("nextStep").GetProperty("turn").GetString());
        Assert.Contains("12:00 МСК", await Step());
        var foreign = await rival.PutAsJsonAsync(path + "/contact", new { agreement = agreed, expectedUpdate = callTime }, Ct);
        Assert.True(foreign.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);
        var company = await JsonAsync(await client.GetAsync($"/api/v1/companies/{Coffee}/applications/{id}", Ct));
        Assert.False(company.TryGetProperty("activeContact", out _));
        Assert.DoesNotContain(agreed.Evidence, company.ToString());
        var other = await JsonAsync(await agent.GetAsync($"/api/v1/agent/clients/{Coffee}/applications/{sibling}", Ct));
        Assert.False(other.TryGetProperty("activeContact", out _));
        var wrongNote = new { kind = (string?)null, evidence = $"Заявку {other.GetProperty("number").GetString()} отклонили." };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await staff.PostAsJsonAsync(bank, wrongNote, Ct)).StatusCode);
        Assert.Equal("MANUAL_REVIEW", (await Card()).GetProperty("status").GetString());

        api.Clock.Now = callTime.AddHours(2).AddSeconds(-1);
        Assert.Contains("Дождитесь", await Step());
        api.Clock.Now = callTime.AddHours(2);
        Assert.Contains("Проверьте, поступил ли ответ", await Step());
        var tasks = await JsonAsync(await agent.GetAsync("/api/v1/agent/tasks", Ct));
        Assert.Contains(tasks.EnumerateArray(), t => t.GetProperty("application").GetProperty("id").GetGuid() == id
            && t.GetProperty("step").GetProperty("action").GetString() == "CHECK_CONTACT");

        var replacement = agreed with { PromisedAt = null, CheckAt = api.Clock.Now.AddMinutes(30), Channel = "чат поддержки" };
        // Перенос на 30 минут здесь только проверяет код. Источник не называет нового срока.
        Assert.Equal(HttpStatusCode.Conflict, (await Save(replacement, initial)).StatusCode);
        var updated = await JsonAsync(await Save(replacement, await Card()));
        Assert.Contains("Срок ответа не согласован", await Step());
        api.Clock.Now = api.Clock.Now.AddMinutes(31);
        Assert.Contains("Оснований считать обещание просроченным сейчас нет", await Step());
        await JsonAsync(await Save(null, updated));
        Assert.Contains("Агент завершил договорённость", await Step());
        Assert.DoesNotContain("Внутренняя проверка", await Step());
        Assert.False((await Card()).TryGetProperty("activeContact", out _));
    }

    private static async Task<Guid> AtBankReviewAsync(ApiFactory api)
    {
        await GrantAsync(api, Coffee);
        var id = await DraftAsync(api, Coffee);
        await InScopeAsync(api, s => s.GetRequiredService<LoanApplicationService>()
            .ConfirmDraftAsync(Coffee, id, new ConsentSet(true, true, true), 1, "Клиент", Ct));
        // Техническая заявка для проверки прав. ИНН, сроки и продукт стенда не входят в правило.
        await InScopeAsync(api, s => s.GetRequiredService<AppDbContext>().Applications.Where(a => a.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.Status, ApplicationStatus.ManualReview), Ct));
        return id;
    }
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
        if (send) await CompleteAndSendAsync(s, draft);
        return draft.Id;
    });

    private static Task<LoanApplication> EditAsync(ApiFactory api, string inn, Guid id, DraftTerms terms) => InScopeAsync(api, async s =>
    {
        var service = s.GetRequiredService<AgentDraftService>();
        var draft = await service.UpdateAsync(Agent, inn, id, terms, (await service.GetAsync(Agent, inn, id, Ct)).DraftRevision, Ct);
        return await CompleteAndSendAsync(s, draft);
    });

    private static async Task<LoanApplication> CompleteAndSendAsync(IServiceProvider services, LoanApplication draft)
    {
        await services.GetRequiredService<DemoDraftChecks>().CompleteAsync(draft, Ct);
        var drafts = services.GetRequiredService<AgentDraftService>();
        return await drafts.SendAsync(Agent, draft.CompanyInn, draft.Id, Ct, acknowledgeWarnings: true);
    }

    private static async Task<HttpClient> AgentClientAsync(ApiFactory api, string login)
    {
        var http = api.CreateClient();
        var token = await JsonAsync(await http.PostAsJsonAsync("/api/v1/agent/login", new { login, password = "alfa-demo" }, Ct));
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.GetProperty("accessToken").GetString());
        return http;
    }

    private static async Task<HttpClient> StaffClientAsync(ApiFactory api, string login)
    {
        var http = api.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await ApiSecurityTests.LoginAsync(http, login));
        return http;
    }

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
        ("GET", "applications/{0}/draft-checks"),
    ];

    private static readonly (string Method, string Path)[] AgentMethods =
    [
        ("GET", "collection"), ("GET", "collection/{0}"), ("GET", "collection/{0}/sources/{0}"),
        ("POST", "collection/{0}/decisions"), ("PUT", "clients/{1}/applications/{0}/contact"),
        ("GET", "me"), ("GET", "tasks"), ("GET", "clients"), ("POST", "mandates"), ("GET", "applications"), ("GET", "commissions"), ("GET", "notifications"),
        ("POST", "clients/{1}/recommendations"), ("POST", "clients/{1}/simulations"), ("POST", "clients/{1}/applications"),
        ("GET", "clients/{1}/applications/{0}"), ("PUT", "clients/{1}/applications/{0}"), ("GET", "clients/{1}/applications/{0}/hint"), ("POST", "clients/{1}/applications/{0}/send"),
        ("POST", "clients/{1}/applications/{0}/documents"), ("POST", "clients/{1}/applications/{0}/cancel"),
        ("GET", "clients/{1}"), ("GET", "clients/{1}/applications/{0}/checks"), ("POST", "clients/{1}/applications/{0}/checks/retry"),
        ("GET", "clients/{1}/applications/{0}/loan"), ("POST", "notifications/{0}/read"), ("POST", "notifications/read"),
        ("GET", "offers"), ("POST", "clients/{1}/tranche-advice"),
        ("GET", "clients/{1}/proposals"), ("POST", "clients/{1}/proposals"), ("POST", "clients/{1}/applications/{0}/proposals"),
        ("POST", "clients/{1}/proposals/{0}/confirm"), ("POST", "clients/{1}/proposals/{0}/reject"), ("POST", "clients/{1}/proposals/{0}/undo"),
        ("POST", "mandates/{0}/renewals"), ("POST", "clients/{1}/tranche-advice/impressions"),
    ];

    /// <summary>Список выше сверяется с живыми маршрутами: новый метод агента без проверки доступа тест не пропустит (P4).</summary>
    [Fact]
    public async Task Agent_route_list_covers_every_agent_endpoint()
    {
        await using var api = await ApiAsync();
        const string prefix = "/api/v1/agent/";
        var live = api.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith(prefix, StringComparison.Ordinal) == true
                && e.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is null)
            .Select(e => (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()!.HttpMethods[0],
                System.Text.RegularExpressions.Regex.Replace(e.RoutePattern.RawText![prefix.Length..].Replace("{inn}", "{1}"), @"\{(?!1\})[^}]+\}", "{0}").TrimEnd('/')))
            .ToHashSet();
        Assert.Empty(live.Except(AgentMethods));
        Assert.Empty(AgentMethods.Except(live));
    }

    private static async Task<HttpStatusCode> CallAsync(HttpClient client, string method, string url)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (url.EndsWith("/documents", StringComparison.Ordinal))
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent("%PDF-1.4"u8.ToArray());
            file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            form.Add(file, "file", "тест.pdf");
            request.Content = form;
        }
        else if (url.EndsWith("/contact", StringComparison.Ordinal))
            request.Content = JsonContent.Create(new { expectedUpdate = DateTimeOffset.UnixEpoch, agreement = (object?)null });
        else if (url.EndsWith("/impressions", StringComparison.Ordinal))
            request.Content = JsonContent.Create(new { impressionId = Guid.NewGuid() });
        else if (url.EndsWith("/renewals", StringComparison.Ordinal))
            request.Content = JsonContent.Create(new { days = 30 });
        else if (url.EndsWith("/recommendations", StringComparison.Ordinal))
            request.Content = JsonContent.Create(new { text = "На ремонт", amount = 800000 });
        else if (method == "POST" && url.EndsWith("/proposals", StringComparison.Ordinal))
            request.Content = url.Contains("/applications/", StringComparison.Ordinal)
                ? JsonContent.Create(new { tool = "RETRY_CHECKS" })
                : JsonContent.Create(new { text = "400 тыс на зарплату" });
        else if (method != "GET") request.Content = JsonContent.Create(new { product = "EXPRESS", amount = 800_000, termMonths = 24, purpose = "Ремонт", collateral = false, umbrella = false });
        using var response = await client.SendAsync(request, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task Assigned_offer_is_scoped_and_counts_as_applied_only_after_client_confirmation()
    {
        await using var api = await ApiAsync();
        using var agent = await AgentClientAsync(api, "sokolova");
        using var other = await AgentClientAsync(api, "demin");
        using var company = await api.CreateClientForAsync(Coffee);
        await GrantAsync(api, Coffee);
        var id = await InScopeAsync(api, async s =>
        {
            var now = s.GetRequiredService<TimeProvider>().GetUtcNow();
            var offer = new BankOffer(Coffee, new(ProductCode.Express, 800_000m, 24, 0.2m, 40_000m, false, null),
                OfferTrigger.Regular, ["По оборотам"], OfferPolicy.Priority(OfferTrigger.Regular, false, null), false, false,
                false, "test", "test", new(0.01, RiskClass.A, 2), now);
            offer.Send(OfferChannel.Agent, "Менеджер", now, Agent.Id);
            var db = s.GetRequiredService<AppDbContext>();
            db.BankOffers.Add(offer);
            await db.SaveChangesAsync(Ct);
            return offer.Id;
        });
        const string offers = "/api/v1/agent/offers";
        var visible = Assert.Single((await JsonAsync(await agent.GetAsync(offers, Ct))).EnumerateArray());
        Assert.Equal(id, visible.GetProperty("id").GetGuid());
        Assert.Equal(Coffee, visible.GetProperty("companyInn").GetString());
        Assert.False(visible.TryGetProperty("internal", out _));
        Assert.Empty((await JsonAsync(await other.GetAsync(offers, Ct))).EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await company.PostAsync($"/api/v1/companies/{Coffee}/offers/{id}/view", null, Ct)).StatusCode);

        var path = $"/api/v1/agent/clients/{Coffee}/applications";
        var terms = new { product = "EXPRESS", amount = 800_000m, termMonths = 24, purpose = "Ремонт", offerId = id };
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(path, terms, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await agent.PostAsJsonAsync(path, terms with { amount = 900_000m }, Ct)).StatusCode);
        var created = await JsonAsync(await agent.PostAsJsonAsync(path, terms, Ct));
        var appId = created.GetProperty("id").GetGuid();
        Assert.Equal("BANK_OFFER", created.GetProperty("source").GetString());
        await InScopeAsync(api, async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            var offer = await db.BankOffers.SingleAsync(o => o.Id == id, Ct);
            Assert.Null(offer.ApplicationId);
            Assert.Equal(OfferStatus.Viewed, offer.Status);
            var draft = await s.GetRequiredService<AgentDraftService>().GetAsync(Agent, Coffee, appId, Ct);
            Assert.Equal(id, draft.BankOfferId);
            return await CompleteAndSendAsync(s, draft);
        });
        await JsonAsync(await ConfirmAsync(company, Coffee, appId));
        await InScopeAsync(api, async s =>
        {
            var applied = await s.GetRequiredService<AppDbContext>().BankOffers.SingleAsync(o => o.Id == id, Ct);
            Assert.Equal(appId, applied.ApplicationId);
            Assert.Equal(OfferStatus.Applied, applied.Status);
            return true;
        });
        Assert.Empty((await JsonAsync(await agent.GetAsync(offers, Ct))).EnumerateArray());
    }

    [Fact]
    public async Task Agent_tranche_advice_matches_client_and_plan_and_choice_survive_a_new_context()
    {
        await using var api = await ApiAsync();
        using var agent = await AgentClientAsync(api, "sokolova");
        using var company = await api.CreateClientForAsync(Coffee);
        var mine = $"/api/v1/agent/clients/{Coffee}";
        var plan = new[]
        {
            new { no = 1, amount = 3_000_000, month = 0, purpose = "Аванс", document = "Договор" },
            new { no = 2, amount = 3_000_000, month = 3, purpose = "Оборудование", document = "Акт" },
        };
        var terms = new { product = "GROWTH", amount = 6_000_000m, termMonths = 36, purpose = "Модернизация производства", plan };
        Assert.Equal(HttpStatusCode.NotFound, (await agent.PostAsJsonAsync(mine + "/tranche-advice", terms, Ct)).StatusCode);
        await GrantAsync(api, Coffee);
        var advice = await JsonAsync(await agent.PostAsJsonAsync(mine + "/tranche-advice", terms, Ct));
        var customerAdvice = await JsonAsync(await company.PostAsJsonAsync($"/api/v1/companies/{Coffee}/tranche-advice", terms, Ct));
        Assert.Equal(customerAdvice.GetRawText(), advice.GetRawText());
        var decision = new { advice = advice.GetProperty("advice").GetString(), benefit = 0m, choice = "DECLINED", reason = "" };
        var draft = new { terms.product, terms.amount, terms.termMonths, terms.purpose, tranches = plan, trancheAdvice = decision };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await agent.PostAsJsonAsync(mine + "/applications", draft, Ct)).StatusCode);
        var accepted = await JsonAsync(await agent.PostAsJsonAsync(mine + "/applications", draft with
        {
            trancheAdvice = decision with { choice = "CHANGED", reason = "Согласованы даты договора" },
        }, Ct));
        var id = accepted.GetProperty("id").GetGuid();
        var saved = await JsonAsync(await agent.GetAsync($"{mine}/applications/{id}", Ct));
        Assert.Equal(2, saved.GetProperty("tranches").GetArrayLength());
        Assert.Equal("CHANGED", saved.GetProperty("trancheAdvice").GetProperty("choice").GetString());
    }

    [Fact]
    // verifies: J5-R5
    public async Task Every_new_client_method_is_closed_for_other_roles_and_companies()
    {
        await using var api = await ApiAsync();
        using var anonymous = api.CreateClient();
        using var other = await api.CreateClientForAsync(Logistics);
        using var agent = await AgentClientAsync(api, "sokolova");
        using var analyst = api.CreateClient();
        analyst.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await ApiSecurityTests.LoginAsync(analyst));

        foreach (var (method, path) in ClientMethods)
        {
            var url = $"/api/v1/companies/{Coffee}/{string.Format(path, Guid.NewGuid())}";
            Assert.Equal((url, HttpStatusCode.Unauthorized), (url, await CallAsync(anonymous, method, url)));
            Assert.Equal((url, HttpStatusCode.Forbidden), (url, await CallAsync(other, method, url)));
            Assert.Equal((url, HttpStatusCode.Forbidden), (url, await CallAsync(analyst, method, url)));
            Assert.Equal((url, HttpStatusCode.Forbidden), (url, await CallAsync(agent, method, url)));
        }
    }

    [Fact]
    // verifies: J8-R2 J8-R4
    public async Task All_agent_routes_enforce_role_and_company_access_at_the_next_request()
    {
        await using var api = await ApiAsync(new Dictionary<string, string?>
        {
            ["Backoffice:Users:2:Login"] = "manager", ["Backoffice:Users:2:Password"] = "test-pass",
            ["Backoffice:Users:2:Name"] = "Менеджер", ["Backoffice:Users:2:Roles:0"] = "manager",
            ["RateLimits:LoginPerMinute"] = "40",
        });
        using var anonymous = api.CreateClient();
        using var client = await api.CreateClientForAsync(Coffee);
        using var analyst = await StaffClientAsync(api, "analyst");
        using var marketing = await StaffClientAsync(api, "marketing");
        using var manager = await StaffClientAsync(api, "manager");
        using var agent = await AgentClientAsync(api, "sokolova");
        using var rival = await AgentClientAsync(api, "demin");
        var mandate = await GrantAsync(api, Coffee);
        var id = await DraftAsync(api, Coffee, send: false);
        foreach (var (method, path) in AgentMethods)
        {
            var url = "/api/v1/agent/" + string.Format(path, id, Coffee);
            Assert.Equal((url, HttpStatusCode.Unauthorized), (url, await CallAsync(anonymous, method, url)));
            foreach (var denied in new[] { client, analyst, marketing, manager })
                Assert.Equal((url, HttpStatusCode.Forbidden), (url, await CallAsync(denied, method, url)));
            if (path.StartsWith("clients/", StringComparison.Ordinal))
                Assert.Equal((url, HttpStatusCode.NotFound), (url, await CallAsync(rival, method, url)));
        }
        Assert.Equal(Agent.Id, (await JsonAsync(await agent.GetAsync("/api/v1/agent/me", Ct))).GetProperty("id").GetString());
        var detail = $"/api/v1/agent/clients/{Coffee}/applications/{id}";
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync(detail, Ct)).StatusCode);
        Assert.Empty((await JsonAsync(await rival.GetAsync("/api/v1/agent/applications", Ct))).EnumerateArray());
        await JsonAsync(await client.PostAsync($"/api/v1/companies/{Coffee}/mandates/{mandate}/revoke", null, Ct));
        foreach (var (method, path) in AgentMethods.Where(p => p.Path.StartsWith("clients/", StringComparison.Ordinal)))
        {
            var url = "/api/v1/agent/" + string.Format(path, id, Coffee);
            Assert.Equal((url, HttpStatusCode.NotFound), (url, await CallAsync(agent, method, url)));
        }
        Assert.Empty((await JsonAsync(await agent.GetAsync("/api/v1/agent/applications", Ct))).EnumerateArray());
        var cfg = api.Services.GetRequiredService<IConfiguration>();
        cfg["Agents:Users:0:Active"] = "false";
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.GetAsync("/api/v1/agent/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/v1/agent/login", new { login = "sokolova", password = "alfa-demo" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Agent_enters_requests_access_edits_sends_and_client_confirms_through_HTTP()
    {
        await using var api = await ApiAsync();
        using var agent = await AgentClientAsync(api, "sokolova");
        using var client = await api.CreateClientForAsync(Coffee);
        var mandate = await JsonAsync(await agent.PostAsJsonAsync("/api/v1/agent/mandates", new { inn = Coffee, termDays = 30 }, Ct));
        var access = $"/api/v1/companies/{Coffee}/mandates/{mandate.GetProperty("id").GetGuid()}";
        await JsonAsync(await client.PostAsync(access + "/confirm", null, Ct));
        var applications = $"/api/v1/agent/clients/{Coffee}/applications";
        var terms = new { product = "EXPRESS", amount = 800_000, termMonths = 24, purpose = "Ремонт" };
        var created = await JsonAsync(await agent.PostAsJsonAsync(applications, terms, Ct));
        var id = created.GetProperty("id").GetGuid();
        var url = $"{applications}/{id}";
        var editUrl = $"{url}?expectedRevision=1";
        var changed = await JsonAsync(await agent.PutAsJsonAsync(editUrl, terms with { amount = 900_000 }, Ct));
        Assert.Equal(HttpStatusCode.Conflict, (await agent.PutAsJsonAsync(editUrl, terms, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await agent.PutAsJsonAsync(url, terms, Ct)).StatusCode);
        var retained = await JsonAsync(await agent.GetAsync(url, Ct));
        Assert.Equal(900_000m, retained.GetProperty("amount").GetDecimal());
        var revision = changed.GetProperty("agent").GetProperty("revision").GetInt32();
        Assert.Equal(2, revision);
        Assert.Equal(HttpStatusCode.Conflict, (await agent.PostAsync(url + "/send", null, Ct)).StatusCode);
        await InScopeAsync(api, async s =>
        {
            var draft = await s.GetRequiredService<AgentDraftService>().GetAsync(Agent, Coffee, id, Ct);
            await s.GetRequiredService<DemoDraftChecks>().CompleteAsync(draft, Ct);
            return true;
        });
        var checks = await JsonAsync(await agent.GetAsync(url + "/checks", Ct));
        Assert.Contains(checks.GetProperty("items").EnumerateArray(), c => c.GetProperty("gate").GetString() == "DOCS_READY" && c.GetProperty("status").GetString() == "WARNING");
        var seen = $"{url}/send?expectedRevision={revision}&checkToken={checks.GetProperty("token").GetString()}";
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await agent.PostAsync(seen, null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await agent.PostAsync($"{url}/send?expectedRevision=1&checkToken={checks.GetProperty("token").GetString()}&acknowledgeWarnings=true", null, Ct)).StatusCode);
        await JsonAsync(await agent.PostAsync(url + "/checks/retry", null, Ct));
        await InScopeAsync(api, async s =>
        {
            var draft = await s.GetRequiredService<AgentDraftService>().GetAsync(Agent, Coffee, id, Ct);
            await s.GetRequiredService<DemoDraftChecks>().CompleteAsync(draft, Ct);
            return true;
        });
        var checkedAgain = await JsonAsync(await agent.GetAsync(url + "/checks", Ct));
        Assert.Equal(revision, checkedAgain.GetProperty("revision").GetInt32());
        Assert.NotEqual(checks.GetProperty("token").GetString(), checkedAgain.GetProperty("token").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await agent.PostAsync(seen + "&acknowledgeWarnings=true", null, Ct)).StatusCode);
        var sent = await JsonAsync(await agent.PostAsync($"{url}/send?expectedRevision={revision}&checkToken={checkedAgain.GetProperty("token").GetString()}&acknowledgeWarnings=true", null, Ct));
        Assert.Equal("AWAITING_CLIENT", sent.GetProperty("status").GetString());
        var summary = await JsonAsync(await client.GetAsync($"/api/v1/companies/{Coffee}/applications/{id}/draft-checks", Ct));
        Assert.False(summary.TryGetProperty("items", out _));
        Assert.Equal(HttpStatusCode.Conflict, (await ConfirmAsync(client, Coffee, id, 1)).StatusCode);
        var submitted = await JsonAsync(await ConfirmAsync(client, Coffee, id, revision));
        Assert.Equal("SUBMITTED", submitted.GetProperty("status").GetString());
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
    // verifies: J8-R7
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
    // verifies: J8-R8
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
        await agentScope.ServiceProvider.GetRequiredService<AgentDraftService>().UpdateAsync(Agent, Coffee, id, Express with { Amount = 3_000_000 }, seen.DraftRevision, Ct);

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

    /// <summary>
    /// P3: агент получает карточку из клиентского DTO, вырезая лишнее (ApplicationDto.ForAgent). Чтобы новое поле клиента
    /// не уехало агенту молча, набор полей DTO заморожен: добавили поле — решите, видит ли его агент, и обновите список.
    /// </summary>
    [Fact]
    public async Task P3_new_client_field_needs_an_explicit_agent_decision()
    {
        var fields = string.Join("\n", FieldsOf(typeof(ApplicationDto))) + "\n";
        var path = Path.Combine(TestsRoot(), "AlfaVovremya.Integration.Tests", "agent-reviewed-fields.txt");
        // Поле добавлено: решите в ApplicationDto.ForAgent, видит ли его агент, затем UPDATE_DOCS=1 dotnet test …
        if (Environment.GetEnvironmentVariable("UPDATE_DOCS") == "1") await File.WriteAllTextAsync(path, fields, Ct);
        Assert.Equal((await File.ReadAllTextAsync(path, Ct)).ReplaceLineEndings("\n"), fields);
    }

    private static string TestsRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Path.Combine(dir.FullName, "backend", "tests") is var path && Directory.Exists(path)) return path;
        throw new DirectoryNotFoundException("backend/tests не найден");
    }

    private static IEnumerable<string> FieldsOf(Type type, string prefix = "", HashSet<Type>? seen = null)
    {
        seen ??= [];
        if (!seen.Add(type)) yield break;
        foreach (var property in type.GetProperties().Where(p => p.GetIndexParameters().Length == 0).OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            var path = prefix + property.Name;
            yield return path;
            var inner = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (inner.IsGenericType && inner.GetGenericArguments() is [var element] && typeof(System.Collections.IEnumerable).IsAssignableFrom(inner)) inner = element;
            if (inner.Namespace?.StartsWith("AlfaVovremya", StringComparison.Ordinal) == true && inner is { IsEnum: false, IsClass: true })
                foreach (var nested in FieldsOf(inner, path + ".", [.. seen])) yield return nested;
        }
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

    [Fact]
    public async Task J5_R3_agent_sees_terms_only_after_bank_decides_and_never_limits()
    {
        await using var services = postgres.CreateServices(new FixedTimeProvider());
        await postgres.ResetAsync();
        var id = await OutboxWorkerTests.SubmitAsync(services, "factory", ProductCode.Secured, 55_000_000, 120);
        var worker = PostgresFixture.CreateWorker(services);
        for (var i = 0; i < 20; i++)
            foreach (var message in await worker.LeaseAsync(Ct)) await worker.ProcessAsync(message, Ct);
        var application = await OutboxWorkerTests.LoadAsync(services, id);
        Assert.Equal(ApplicationStatus.ManualReview, application.Status);
        Assert.NotNull(application.Decision!.Offer); // движок условия посчитал, но банк ещё не решил

        var dto = ApplicationDto.ForAgent(application).Decision!;
        Assert.Null(dto.Offer);
        Assert.Equal((0m, 0m, null), (dto.Limit, dto.MaxAmountByDscr, dto.MaxAmountByCollateral));
    }

    /// <summary>
    /// P1: симулятор и подбор не раскрывают агенту предел лимита. Агент вводит заведомо большую сумму — банк дал бы
    /// контроферту, но агент видит только «банк предложит условия после рассмотрения», без суммы, срока и ставки.
    /// </summary>
    [Fact]
    public async Task J5_R3_agent_simulation_never_shows_counter_offer_amounts()
    {
        await using var api = await ApiAsync();
        using var agent = await AgentClientAsync(api, "sokolova");
        await GrantAsync(api, Coffee);
        var big = new LoanRequest(ProductCode.Express, 5_000_000, 24, false, false);
        var bank = await InScopeAsync(api, s => s.GetRequiredService<AlfaVovremya.Application.Companies.CompanyInsightsService>().SimulateAsync(Coffee, big, Ct));
        Assert.Equal(Outcome.CounterOffer, bank.Outcome); // банк дал бы меньше — именно это число агент не должен увидеть
        var counter = bank.Offer!;

        var url = $"/api/v1/agent/clients/{Coffee}/simulations";
        var response = await agent.PostAsJsonAsync(url, new { product = "EXPRESS", amount = 5_000_000, termMonths = 24, collateral = false, umbrella = false }, Ct);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        var dto = await JsonAsync(response);
        Assert.Equal("AFTER_REVIEW", dto.GetProperty("outcome").GetString());
        Assert.False(HasOffer(dto));
        Assert.Contains("после рассмотрения", dto.GetProperty("hint").GetString());
        foreach (var number in new[] { counter.Amount, counter.MonthlyPayment, counter.Overpayment })
            Assert.DoesNotContain(number.ToString(System.Globalization.CultureInfo.InvariantCulture), raw, StringComparison.Ordinal);

        // На условиях, с которыми банк согласен, агент видит ставку и платёж по своей же сумме
        var ok = await JsonAsync(await agent.PostAsJsonAsync(url, new { product = "EXPRESS", amount = 300_000, termMonths = 12, collateral = false, umbrella = false }, Ct));
        Assert.Equal("PRELIMINARY", ok.GetProperty("outcome").GetString());
        Assert.Equal((300_000m, 12), (ok.GetProperty("offer").GetProperty("amount").GetDecimal(), ok.GetProperty("offer").GetProperty("termMonths").GetInt32()));

        // Подбор продуктов: без суммы банк ответил бы «до N ₽» — агенту условия не отдаются
        var picks = await agent.PostAsJsonAsync($"/api/v1/agent/clients/{Coffee}/recommendations", new { text = "Нужны деньги на ремонт" }, Ct);
        var products = (await JsonAsync(picks)).GetProperty("products").EnumerateArray().ToList();
        Assert.NotEmpty(products);
        Assert.All(products, p => Assert.False(HasOffer(p)));
        var tooMuch = await JsonAsync(await agent.PostAsJsonAsync($"/api/v1/agent/clients/{Coffee}/recommendations", new { text = "На ремонт", amount = 5_000_000, termMonths = 24 }, Ct));
        Assert.All(tooMuch.GetProperty("products").EnumerateArray(), p =>
            Assert.True(!HasOffer(p) || p.GetProperty("offer").GetProperty("amount").GetDecimal() == 5_000_000m));
    }

    private static bool HasOffer(JsonElement e) => e.TryGetProperty("offer", out var offer) && offer.ValueKind != JsonValueKind.Null;

    /// <summary>P2: ИНН вне реестра и компания не из банка — одинаковые код и тело. Перебором не узнать, кто клиент Альфы.</summary>
    [Fact]
    public async Task Mandate_request_refusal_does_not_reveal_who_banks_with_alfa()
    {
        await using var api = await ApiAsync();
        using var agent = await AgentClientAsync(api, "sokolova");
        async Task<(HttpStatusCode, string?, string?)> RefusalAsync(string inn)
        {
            var response = await agent.PostAsJsonAsync("/api/v1/agent/mandates", new { inn, termDays = 30 }, Ct);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            return (response.StatusCode, body.GetProperty("title").GetString(), body.GetProperty("detail").GetString());
        }
        var notRegistered = await RefusalAsync("7707083893");
        var notClient = await RefusalAsync(SeedPersonas.Get("retail").Inn);
        Assert.Equal(HttpStatusCode.NotFound, notRegistered.Item1);
        Assert.Equal(notRegistered, notClient);
        Assert.Equal(AgentMandateService.RequestRefused, notClient.Item3);
    }

    [Fact]
    public async Task Mandate_requests_are_rate_limited_per_agent()
    {
        await using var api = await ApiAsync(new Dictionary<string, string?> { ["RateLimits:MandatesPerMinute"] = "3" });
        using var agent = await AgentClientAsync(api, "sokolova");
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
            codes.Add((await agent.PostAsJsonAsync("/api/v1/agent/mandates", new { inn = "7707083893", termDays = 30 }, Ct)).StatusCode);
        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.TooManyRequests], codes);
    }

    [Fact]
    public async Task J8_R5_agent_sees_client_name_only_while_access_is_active()
    {
        await using var api = await ApiAsync(new Dictionary<string, string?> { ["Demo:AllowReset"] = "true" });
        using var staff = await StaffClientAsync(api, "analyst");
        Assert.Equal(HttpStatusCode.NoContent, await CallAsync(staff, "POST", "/api/v1/demo/reset"));
        using var http = await AgentClientAsync(api, "sokolova");
        var rows = (await JsonAsync(await http.GetAsync("/api/v1/agent/clients", Ct))).EnumerateArray().ToList();
        string? Name(string inn) => rows.Single(r => r.GetProperty("companyInn").GetString() == inn).TryGetProperty("companyName", out var n) ? n.GetString() : null;
        var coffee = rows.Single(r => r.GetProperty("companyInn").GetString() == Coffee);
        Assert.Equal("Кофейня «Зерно»", coffee.GetProperty("companyShortName").GetString());
        Assert.Equal("ИП Смирнова Анна Викторовна", Name(Coffee));
        using var client = await api.CreateClientForAsync(Coffee);
        var mandateId = coffee.GetProperty("id").GetGuid();
        await CallAsync(client, "POST", $"/api/v1/companies/{Coffee}/mandates/{mandateId}/revoke");
        var refreshed = await JsonAsync(await http.GetAsync("/api/v1/agent/clients", Ct));
        var revoked = refreshed.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == mandateId);
        Assert.False(revoked.TryGetProperty("companyShortName", out var shortName) && shortName.GetString() != null);
        Assert.Equal("ООО «ВолгаТрансЛогистик»", Name(Logistics));
        Assert.Null(Name(SeedPersonas.Get("construction").Inn)); // запрос ждёт ответа клиента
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
            await CompleteAndSendAsync(s, draft);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Expired_or_revoked_mandate_hides_application_notifications_before_count_and_pagination(bool expire)
    {
        await using var api = await ApiAsync();
        var mandate = await GrantAsync(api, Coffee);
        var id = await DraftAsync(api, Coffee);
        using var client = await api.CreateClientForAsync(Coffee);
        using var initialAgent = await AgentClientAsync(api, "sokolova");
        await JsonAsync(await ConfirmAsync(client, Coffee, id));
        const string inbox = "/api/v1/agent/notifications";
        var active = await JsonAsync(await initialAgent.GetAsync(inbox, Ct));
        Assert.Contains(active.GetProperty("items").EnumerateArray(),
            n => n.TryGetProperty("applicationId", out var applicationId) && applicationId.ValueKind == JsonValueKind.String && applicationId.GetGuid() == id);
        if (expire) api.Clock.Now = api.Clock.Now.AddDays(91);
        else await JsonAsync(await client.PostAsync($"/api/v1/companies/{Coffee}/mandates/{mandate}/revoke", null, Ct));
        var hidden = await InScopeAsync(api, async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            var late = Enumerable.Range(1, 55).Select(i => new Notification(RecipientRole.Agent, Agent.Id,
                "Банк просит документы", "Запрос банка по заявке клиента", api.Clock.GetUtcNow().AddSeconds(i), id)).ToArray();
            db.Notifications.AddRange(late);
            await db.SaveChangesAsync(Ct);
            return late[0].Id;
        });

        using var agent = await AgentClientAsync(api, "sokolova");
        var result = await JsonAsync(await agent.GetAsync(inbox + "?unread=true", Ct));
        var visible = result.GetProperty("items").EnumerateArray().ToArray();
        Assert.NotEmpty(visible);
        Assert.All(visible, n => Assert.Equal(mandate, n.GetProperty("mandateId").GetGuid()));
        Assert.Equal(visible.Length, result.GetProperty("unread").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, await CallAsync(agent, "POST", $"{inbox}/{hidden}/read"));
        Assert.Equal(HttpStatusCode.NoContent, await CallAsync(agent, "POST", $"{inbox}/read"));
        Assert.True(await InScopeAsync(api, s => s.GetRequiredService<AppDbContext>().Notifications.AnyAsync(n => n.Id == hidden && n.ReadAt == null, Ct)));
        Assert.Equal(0, (await JsonAsync(await agent.GetAsync(inbox, Ct))).GetProperty("unread").GetInt32());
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

    [Fact]
    public async Task Revoke_waits_for_inflight_create_then_closes_that_draft()
    {
        await using var api = await ApiAsync();
        var mandate = await GrantAsync(api, Coffee);
        await using var creator = api.Services.CreateAsyncScope();
        await using var revoker = api.Services.CreateAsyncScope();
        await using var observer = api.Services.CreateAsyncScope();
        var creatorDb = creator.ServiceProvider.GetRequiredService<AppDbContext>();
        var revokerDb = revoker.ServiceProvider.GetRequiredService<AppDbContext>();
        var observerDb = observer.ServiceProvider.GetRequiredService<AppDbContext>();
        await revokerDb.Database.OpenConnectionAsync(Ct);
        var pid = await revokerDb.Database.SqlQuery<int>($"SELECT pg_backend_pid() AS \"Value\"").SingleAsync(Ct);
        await using var transaction = await creatorDb.Database.BeginTransactionAsync(Ct);
        var draft = await creator.ServiceProvider.GetRequiredService<AgentDraftService>().CreateAsync(Agent, Coffee, Express, null, Ct);
        var revoke = revoker.ServiceProvider.GetRequiredService<AgentMandateService>().RevokeAsync(Coffee, mandate, "Клиент", Ct);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var waiting = false;
        while (!revoke.IsCompleted && elapsed.Elapsed < TimeSpan.FromSeconds(10))
        {
            waiting = await observerDb.Database.SqlQuery<bool>(
                $"SELECT cardinality(pg_blocking_pids({pid})) > 0 AS \"Value\"").SingleAsync(Ct);
            if (waiting) break;
            await Task.Delay(20, Ct);
        }
        await transaction.CommitAsync(Ct);
        await revoke;
        Assert.True(waiting, "Отзыв должен дождаться транзакции создания черновика");
        var final = await observerDb.Applications.AsNoTracking().SingleAsync(a => a.Id == draft.Id, Ct);
        Assert.Equal(ApplicationStatus.Cancelled, final.Status);
        Assert.False(await observerDb.Applications.AnyAsync(a => a.AgentId == Agent.Id && a.CompanyInn == Coffee &&
            (a.Status == ApplicationStatus.Draft || a.Status == ApplicationStatus.AwaitingClient), Ct));
    }

    // ---------- Демо-данные ----------

    [Fact]
    public async Task Demo_reset_restores_agents_and_applications_at_different_stages_and_seeding_is_idempotent()
    {
        await using var api = await ApiAsync(new Dictionary<string, string?> { ["Demo:AllowReset"] = "true" });
        using var http = await StaffClientAsync(api, "analyst");
        Assert.Equal(HttpStatusCode.NoContent, await CallAsync(http, "POST", "/api/v1/demo/reset"));
        using var agent = await AgentClientAsync(api, "sokolova");
        async Task<Guid> CommissionAsync()
        {
            var data = await JsonAsync(await agent.GetAsync("/api/v1/agent/commissions", Ct));
            var row = Assert.Single(data.EnumerateArray());
            Assert.Equal(1, row.GetProperty("trancheNo").GetInt32());
            Assert.Equal(300_000m, row.GetProperty("baseAmount").GetDecimal());
            Assert.Equal(1_500m, row.GetProperty("amount").GetDecimal());
            var id = row.GetProperty("applicationId").GetGuid();
            var application = await JsonAsync(await agent.GetAsync($"/api/v1/agent/clients/{Coffee}/applications/{id}", Ct));
            Assert.Equal("DISBURSED", application.GetProperty("status").GetString());
            return row.GetProperty("id").GetGuid();
        }
        var originalCommission = await CommissionAsync();
        var before = await SnapshotAsync(api);
        Assert.Contains((Logistics, ApplicationStatus.AwaitingClient), before.Applications);
        Assert.Contains((Logistics, ApplicationStatus.Draft), before.Applications);
        Assert.Contains((Coffee, ApplicationStatus.Draft), before.Applications);
        Assert.Contains((SeedPersonas.Get("factory").Inn, ApplicationStatus.Submitted), before.Applications);
        Assert.Contains((SeedPersonas.Get("factory").Inn, ApplicationStatus.Draft), before.Applications);
        Assert.Equal([MandateStatus.Pending, MandateStatus.Active, MandateStatus.Revoked], before.Mandates.Distinct().Order());

        await InScopeAsync(api, async s => { await s.GetRequiredService<DemoData>().SeedAsync(Ct); return 0; }); // перезапуск API
        Assert.Equal(before.Applications, (await SnapshotAsync(api)).Applications);

        Assert.Equal(originalCommission, await CommissionAsync());

        // На демо клиент отозвал доступ и отклонил заявку: перезапуск ничего не возвращает и не падает
        using var client = await api.CreateClientForAsync(Logistics);
        var mandate = (await JsonAsync(await client.GetAsync($"/api/v1/companies/{Logistics}/mandates", Ct)))[0].GetProperty("id").GetGuid();
        await CallAsync(client, "POST", $"/api/v1/companies/{Logistics}/mandates/{mandate}/revoke");
        await InScopeAsync(api, async s => { await s.GetRequiredService<DemoData>().SeedAsync(Ct); return 0; });
        Assert.DoesNotContain((Logistics, ApplicationStatus.AwaitingClient), (await SnapshotAsync(api)).Applications);

        Assert.Equal(HttpStatusCode.NoContent, await CallAsync(http, "POST", "/api/v1/demo/reset"));
        Assert.Equal(before.Applications, (await SnapshotAsync(api)).Applications);
        Assert.NotEqual(originalCommission, await CommissionAsync());
    }

    private static Task<(List<(string, ApplicationStatus)> Applications, List<MandateStatus> Mandates)> SnapshotAsync(ApiFactory api) => InScopeAsync(api, async s =>
    {
        var db = s.GetRequiredService<AppDbContext>();
        var applications = await db.Applications.AsNoTracking().ToListAsync(Ct);
        var mandates = await db.AgentMandates.AsNoTracking().ToListAsync(Ct);
        return (applications.Select(a => (a.CompanyInn, a.Status)).OrderBy(x => x.CompanyInn).ThenBy(x => x.Status).ToList(), mandates.Select(m => m.Status).ToList());
    });
}
