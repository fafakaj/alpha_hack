using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AlfaVovremya.TestKit;

namespace AlfaVovremya.Integration.Tests;

/// <summary>Защита API на уровне HTTP: демо-методы, авторство в журнале, роли, ключи сессий.</summary>
[Collection(PostgresCollection.Name)]
public class ApiSecurityTests(PostgresFixture postgres)
{
    private static readonly string CoffeeInn = SeedPersonas.Get("coffee").Inn;

    [Theory]
    [InlineData(false, HttpStatusCode.NotFound)]
    [InlineData(true, HttpStatusCode.OK)]
    public async Task Demo_statement_is_available_only_on_demo_stand(bool allowReset, HttpStatusCode expected)
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres),
            new Dictionary<string, string?> { ["Demo:AllowReset"] = allowReset ? "true" : "false" });
        using var client = await api.CreateClientForAsync(CoffeeInn);

        var response = await client.GetAsync($"/api/v1/companies/{CoffeeInn}/demo-statement", TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task J11_R6_demo_statement_needs_token_of_the_same_company()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres), new Dictionary<string, string?> { ["Demo:AllowReset"] = "true" });
        using var anonymous = api.CreateClient();
        using var logistics = await api.CreateClientForAsync(SeedPersonas.Get("logistics").Inn);

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/v1/companies/{CoffeeInn}/demo-statement", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await logistics.GetAsync($"/api/v1/companies/{CoffeeInn}/demo-statement", TestContext.Current.CancellationToken)).StatusCode);
    }

    /// <summary>Сброс, сбои и тестовые компании — только сотруднику банка, даже если флаг демо включён.</summary>
    [Theory]
    [InlineData("/api/v1/demo/reset")]
    [InlineData("/api/v1/demo/faults")]
    [InlineData("/api/v1/demo/companies")]
    [InlineData("/api/v1/demo/income")]
    public async Task J11_R6_demo_methods_need_bank_staff(string path)
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres), new Dictionary<string, string?> { ["Demo:AllowReset"] = "true", ["Demo:AllowTimeTravel"] = "true" });
        using var anonymous = api.CreateClient();
        using var company = await api.CreateClientForAsync(CoffeeInn);
        using var staff = api.CreateClient();
        staff.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", await LoginAsync(staff));
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(path, new { }, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await company.PostAsJsonAsync(path, new { }, ct)).StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync(path, new { }, ct)).StatusCode);
    }

    internal static object OverdraftRequest(decimal amount = 450_000) => new
    {
        product = "OVERDRAFT", amount, termMonths = 12, purpose = "Кассовый разрыв", collateral = false, umbrella = false,
        consents = new { creditBureau = true, personalData = true, taxData = true }, source = "MANUAL",
    };

    [Fact]
    public async Task Client_cannot_sign_journal_as_bank_employee()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var client = await api.CreateClientForAsync(CoffeeInn);
        // Заголовок задаёт любой: клиент «назвался» аналитиком
        client.DefaultRequestHeaders.Add("X-Demo-User", Uri.EscapeDataString("Андеррайтер Е. Волкова"));

        var response = await client.PostAsJsonAsync($"/api/v1/companies/{CoffeeInn}/applications", OverdraftRequest(), TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var actor = body.RootElement.GetProperty("history")[0].GetProperty("actor").GetString();
        Assert.Equal("Клиент (назвался: Андеррайтер Е. Волкова)", actor);
    }

    [Fact]
    public async Task Client_without_name_is_journaled_as_client()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var client = await api.CreateClientForAsync(CoffeeInn);
        client.DefaultRequestHeaders.Add("X-Demo-User", Uri.EscapeDataString("Клиент"));

        var response = await client.PostAsJsonAsync($"/api/v1/companies/{CoffeeInn}/applications", OverdraftRequest(), TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        Assert.Equal("Клиент", body.RootElement.GetProperty("history")[0].GetProperty("actor").GetString());
    }

    internal static async Task<string> LoginAsync(HttpClient client, string login = "analyst", string password = "test-pass")
    {
        var response = await client.PostAsJsonAsync("/api/v1/backoffice/login", new { login, password }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return body.RootElement.GetProperty("accessToken").GetString()!;
    }

    [Fact]
    public async Task Backoffice_token_survives_api_restart()
    {
        var database = await ApiFactory.CreateDatabaseAsync(postgres);
        string token;
        await using (var first = new ApiFactory(database))
        {
            using var client = first.CreateClient();
            token = await LoginAsync(client);
        }

        // Новый экземпляр API (перезапуск контейнера или второй экземпляр за балансировщиком): ключи — из общей базы
        await using var second = new ApiFactory(database);
        using var again = second.CreateClient();
        again.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var me = await again.GetAsync("/api/v1/backoffice/me", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        // Ключ — в базе, а не в файле профиля: в контейнере файловая система только для чтения
        await using var connection = new Npgsql.NpgsqlConnection(database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var count = new Npgsql.NpgsqlCommand("SELECT count(*) FROM data_protection_keys", connection);
        Assert.True((long)(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken))! > 0);
    }

    [Fact]
    public async Task Request_id_is_returned_and_used_as_trace_id_of_errors()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/companies/7700000000/session") { Content = JsonContent.Create(new { password = "x" }) };
        request.Headers.Add("X-Request-Id", "nginx-4f2a9c");

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode); // ИНН с неверной контрольной суммой
        Assert.Equal("nginx-4f2a9c", response.Headers.GetValues("X-Request-Id").Single());
        Assert.Equal("nginx-4f2a9c", problem.RootElement.GetProperty("traceId").GetString());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task Unsafe_request_id_is_replaced_with_own()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/companies/7700000000/session") { Content = JsonContent.Create(new { password = "x" }) };
        request.Headers.TryAddWithoutValidation("X-Request-Id", "<script>alert(1)</script>");

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var id = response.Headers.GetValues("X-Request-Id").Single();
        Assert.Matches("^[0-9a-f]{32}$", id);
        Assert.Equal(id, problem.RootElement.GetProperty("traceId").GetString());
    }

    [Fact]
    public async Task Openapi_marks_backoffice_methods_with_bearer_security()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var client = api.CreateClient();
        using var doc = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json", TestContext.Current.CancellationToken));
        var root = doc.RootElement;

        var scheme = root.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        Assert.Equal("http", scheme.GetProperty("type").GetString());
        Assert.Equal("bearer", scheme.GetProperty("scheme").GetString());
        var queue = root.GetProperty("paths").GetProperty("/api/v1/backoffice/applications").GetProperty("get");
        Assert.True(queue.TryGetProperty("security", out _));
        Assert.True(queue.GetProperty("responses").TryGetProperty("403", out _));
        // Кабинет клиента — по токену сессии; вход аналитика, выдача сессии и каталог — без токена
        Assert.True(root.GetProperty("paths").GetProperty("/api/v1/companies/{inn}").GetProperty("get").TryGetProperty("security", out _));
        Assert.False(root.GetProperty("paths").GetProperty("/api/v1/companies/{inn}/session").GetProperty("post").TryGetProperty("security", out _));
        Assert.False(root.GetProperty("paths").GetProperty("/api/v1/backoffice/login").GetProperty("post").TryGetProperty("security", out _));
        Assert.False(root.GetProperty("paths").GetProperty("/api/v1/products").GetProperty("get").TryGetProperty("security", out _));
    }

    [Fact]
    public async Task Marketing_gets_403_problem_on_analyst_method()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", await LoginAsync(client, "marketing"));

        var response = await client.GetAsync("/api/v1/backoffice/applications", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>J16: предпросмотр контроферты закрыт так же, как само решение.</summary>
    [Fact]
    public async Task J16_counter_offer_preview_is_for_analyst_only()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        var ct = TestContext.Current.CancellationToken;
        var url = $"/api/v1/backoffice/applications/{Guid.NewGuid()}/decision/preview";
        var body = new { amount = 500_000, termMonths = 12, rate = 0.25 };

        using var anonymous = api.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(url, body, ct)).StatusCode);
        using var company = await api.CreateClientForAsync(CoffeeInn);
        Assert.Equal(HttpStatusCode.Forbidden, (await company.PostAsJsonAsync(url, body, ct)).StatusCode);
        foreach (var (login, expected) in new[] { ("marketing", HttpStatusCode.Forbidden), ("analyst", HttpStatusCode.NotFound) })
        {
            using var staff = api.CreateClient();
            staff.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", await LoginAsync(staff, login));
            Assert.Equal(expected, (await staff.PostAsJsonAsync(url, body, ct)).StatusCode);
        }
    }

    [Fact]
    public async Task Repeat_with_same_idempotency_key_returns_200_with_same_application()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var client = await api.CreateClientForAsync(CoffeeInn);
        HttpRequestMessage Request(object body)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/companies/{CoffeeInn}/applications") { Content = JsonContent.Create(body) };
            request.Headers.Add("Idempotency-Key", "double-click-1");
            return request;
        }

        var first = await client.SendAsync(Request(OverdraftRequest()), TestContext.Current.CancellationToken);
        var repeat = await client.SendAsync(Request(OverdraftRequest()), TestContext.Current.CancellationToken);
        var otherPurpose = await client.SendAsync(Request(new
        {
            product = "OVERDRAFT", amount = 450_000, termMonths = 12, purpose = "Закупка товара", collateral = false, umbrella = false,
            consents = new { creditBureau = true, personalData = true, taxData = true }, source = "MANUAL",
        }), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        using var a = JsonDocument.Parse(await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        using var b = JsonDocument.Parse(await repeat.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(a.RootElement.GetProperty("id").GetString(), b.RootElement.GetProperty("id").GetString());
        // Тот же ключ с другой целью — это другой запрос, а не повтор
        Assert.Equal(HttpStatusCode.UnprocessableEntity, otherPurpose.StatusCode);
    }

    [Fact]
    public async Task Request_body_over_6_mb_is_rejected_with_413_problem()
    {
        // Как client_max_body_size 6m в nginx: API в обход прокси тоже не принимает тело больше 6 МБ
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var client = await api.CreateClientForAsync(CoffeeInn);
        var documents = $"/api/v1/companies/{CoffeeInn}/applications/{Guid.NewGuid()}/documents";
        MultipartFormDataContent Upload(int bytes) => new() { { new ByteArrayContent(new byte[bytes]), "file", "statement.pdf" } };

        var json = await client.PostAsync($"/api/v1/companies/{CoffeeInn}/applications",
            new StringContent($"{{\"purpose\":\"{new string('x', 7 * 1024 * 1024)}\"}}", System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
        var file = await client.PostAsync(documents, Upload(7 * 1024 * 1024), TestContext.Current.CancellationToken);
        // Файл от 5 до 6 МБ проходит лимит тела и получает свой отказ — про размер документа
        var document = await client.PostAsync(documents, Upload(5 * 1024 * 1024 + 1), TestContext.Current.CancellationToken);

        foreach (var response in new[] { json, file })
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal("Запрос больше 6 МБ", problem.RootElement.GetProperty("detail").GetString());
        }
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, document.StatusCode);
        Assert.Contains("Файл больше 5 МБ", await document.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private async Task<ApiFactory> ApiBehindAsync(string remoteIp) =>
        new(await ApiFactory.CreateDatabaseAsync(postgres), new Dictionary<string, string?>
        {
            ["RateLimits:ReadsPerMinute"] = "2",
            ["RateLimits:LoginPerMinute"] = "2",
            ["ForwardedHeaders:KnownNetworks:0"] = "172.31.250.0/24",
        }) { RemoteIp = System.Net.IPAddress.Parse(remoteIp) };

    /// <summary>Анонимный запрос по ИНН — выдача сессии кабинета: у неё тот же лимит чтения, что у профиля.</summary>
    private static async Task<HttpStatusCode> ReadProfileAsync(HttpClient client, string forwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/companies/{CoffeeInn}/session") { Content = JsonContent.Create(new { password = ApiFactory.DemoPassword }) };
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return (await client.SendAsync(request, TestContext.Current.CancellationToken)).StatusCode;
    }

    [Fact]
    public async Task Company_profile_reads_are_rate_limited_per_client_behind_trusted_proxy()
    {
        // nginx в сети compose: X-Forwarded-For — настоящий адрес клиента, у каждого клиента свой лимит
        await using var api = await ApiBehindAsync("172.31.250.5");
        using var client = api.CreateClient();

        Assert.Equal(HttpStatusCode.OK, await ReadProfileAsync(client, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.OK, await ReadProfileAsync(client, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await ReadProfileAsync(client, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.OK, await ReadProfileAsync(client, "203.0.113.2"));
    }

    [Fact]
    public async Task Forwarded_for_from_untrusted_network_is_ignored()
    {
        // Соседняя частная сеть — не наш прокси: подменой X-Forwarded-For лимит не обойти
        await using var api = await ApiBehindAsync("10.0.0.7");
        using var client = api.CreateClient();

        Assert.Equal(HttpStatusCode.OK, await ReadProfileAsync(client, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.OK, await ReadProfileAsync(client, "203.0.113.2"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await ReadProfileAsync(client, "203.0.113.3"));
    }
}
