using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AlfaVovremya.TestKit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>
/// Кабинет клиента по токену сессии: токен привязан к ИНН. Без токена — 401, токен другой компании или сотрудника — 403.
/// Раньше хватало публичного ИНН в пути, и любой мог принять и подписать оферту за чужую компанию.
/// </summary>
[Collection(PostgresCollection.Name)]
public class ClientSessionTests(PostgresFixture postgres)
{
    private static readonly string CoffeeInn = SeedPersonas.Get("coffee").Inn;
    private static readonly string LogisticsInn = SeedPersonas.Get("logistics").Inn;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object GrowthRequest => new
    {
        product = "GROWTH", amount = 5_000_000, termMonths = 36, purpose = "Покупка транспорта", collateral = false, umbrella = false,
        consents = new { creditBureau = true, personalData = true, taxData = true }, source = "MANUAL",
    };

    [Fact]
    public async Task Token_of_one_company_cannot_touch_application_of_another()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var logistics = await api.CreateClientForAsync(LogisticsInn);
        var created = await logistics.PostAsJsonAsync($"/api/v1/companies/{LogisticsInn}/applications", GrowthRequest, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        using var coffee = await api.CreateClientForAsync(CoffeeInn);
        var path = $"/api/v1/companies/{LogisticsInn}/applications/{id}";

        Assert.Equal(HttpStatusCode.Forbidden, (await coffee.GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await coffee.PostAsync(path + "/offer/accept", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await coffee.PostAsync(path + "/sign", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await coffee.GetAsync($"/api/v1/companies/{LogisticsInn}/applications", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await logistics.GetAsync(path, Ct)).StatusCode);
    }

    [Fact]
    public async Task Client_methods_without_token_return_401_problem_and_public_ones_stay_open()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var anonymous = api.CreateClient();

        var response = await anonymous.GetAsync($"/api/v1/companies/{CoffeeInn}/applications", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/v1/companies/{CoffeeInn}/cashflow", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/v1/products", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/v1/companies", Ct)).StatusCode);
    }

    [Fact]
    public async Task Staff_and_client_tokens_do_not_open_each_others_methods()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var coffee = await api.CreateClientForAsync(CoffeeInn);
        Assert.Equal(HttpStatusCode.Forbidden, (await coffee.GetAsync("/api/v1/backoffice/applications", Ct)).StatusCode);

        using var analyst = api.CreateClient();
        var login = await analyst.PostAsJsonAsync("/api/v1/backoffice/login", new { login = "analyst", password = "test-pass" }, Ct);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("accessToken").GetString();
        analyst.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Forbidden, (await analyst.GetAsync($"/api/v1/companies/{CoffeeInn}/applications", Ct)).StatusCode);
    }

    private static Task<HttpResponseMessage> PostPasswordAsync(HttpClient client, string inn, string action, string? password) =>
        client.PostAsJsonAsync($"/api/v1/companies/{inn}/{action}", new { password }, Ct);

    [Theory]
    [InlineData("1234567890", HttpStatusCode.UnprocessableEntity)] // контрольная сумма не сходится
    [InlineData("7707083893", HttpStatusCode.Unauthorized)] // ИНН верный, но кабинета нет — как неверный пароль
    public async Task Session_needs_valid_inn_and_existing_cabinet(string inn, HttpStatusCode expected)
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var client = api.CreateClient();

        Assert.Equal(expected, (await PostPasswordAsync(client, inn, "session", ApiFactory.DemoPassword)).StatusCode);
    }

    [Fact]
    public async Task Knowing_inn_is_not_enough_wrong_or_missing_password_gives_401()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var client = api.CreateClient();

        var wrong = await PostPasswordAsync(client, CoffeeInn, "session", "guess-123");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal("application/problem+json", wrong.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostPasswordAsync(client, CoffeeInn, "session", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostPasswordAsync(client, CoffeeInn, "session", ApiFactory.DemoPassword)).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task New_company_registers_once_and_then_signs_in_only_with_its_password(bool softBureau)
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        var inn = SeedPersonas.Get("construction").Inn;
        api.Gateway.NotInDemoList.Add(inn); // есть в реестре, но не демо — как клиент из онбординга
        using var client = api.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostPasswordAsync(client, inn, "session", ApiFactory.DemoPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostPasswordAsync(client, inn, "registration", "short")).StatusCode);
        var registered = await client.PostAsJsonAsync($"/api/v1/companies/{inn}/registration", new { password = "stroy-2026!", softBureau }, Ct);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        var token = (await registered.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var saved = await client.GetFromJsonAsync<JsonElement>($"/api/v1/companies/{inn}/offer-preferences", Ct);
        Assert.Equal(softBureau, saved.GetProperty("softBureau").GetBoolean());

        // Занятый ИНН второй раз не регистрируется: иначе кто угодно перехватил бы кабинет новым паролем
        Assert.Equal(HttpStatusCode.Conflict, (await PostPasswordAsync(client, inn, "registration", "other-pass-1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostPasswordAsync(client, inn, "session", "other-pass-1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostPasswordAsync(client, inn, "session", "stroy-2026!")).StatusCode);
    }

    [Fact]
    public async Task Demo_company_cannot_be_registered_and_unknown_company_is_404()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var client = api.CreateClient();

        Assert.Equal(HttpStatusCode.Conflict, (await PostPasswordAsync(client, CoffeeInn, "registration", "my-own-pass")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostPasswordAsync(client, "7707083893", "registration", "my-own-pass")).StatusCode);
    }

    [Fact]
    public async Task Every_company_method_except_session_requires_client_token()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        var endpoints = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/companies/{inn}", StringComparison.Ordinal) == true)
            .ToList();
        Assert.NotEmpty(endpoints);

        // Новый метод по ИНН без токена клиента — тест красный: так метод не останется открытым по ошибке
        var open = endpoints
            .Where(e => !e.RoutePattern.RawText!.EndsWith("/session", StringComparison.Ordinal) && !e.RoutePattern.RawText.EndsWith("/registration", StringComparison.Ordinal))
            .Where(e => e.Metadata.GetOrderedMetadata<IAuthorizeData>().All(a => a.Policy != "Client"))
            .Select(e => e.RoutePattern.RawText)
            .ToList();
        Assert.Empty(open);
    }

    [Fact]
    public async Task Every_anonymous_and_client_method_has_rate_limit()
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        // Методы сотрудников банка — за входом аналитика; всё остальное (без входа и кабинет клиента) — с лимитом запросов
        var unlimited = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/", StringComparison.Ordinal) == true)
            .Where(e => e.Metadata.GetOrderedMetadata<IAuthorizeData>().All(a => a.Policy is null or "Client") || e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Where(e => e.Metadata.GetMetadata<EnableRateLimitingAttribute>() is null && e.Metadata.GetMetadata<AlfaVovremya.Api.SharedLoginLimitMetadata>() is null)
            .Select(e => $"{e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.FirstOrDefault()} {e.RoutePattern.RawText}")
            .ToList();
        Assert.Empty(unlimited);
    }

    [Fact]
    public async Task Cabinet_reads_are_counted_per_company_not_per_address()
    {
        // Четыре эксперта на одном стенде — один адрес (127.0.0.1 за nginx): кабинеты компаний не делят общий лимит адреса
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        var reads = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/companies/{inn}", StringComparison.Ordinal) == true)
            .Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") == true)
            .Where(e => e.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName != "client")
            .Select(e => e.RoutePattern.RawText)
            .ToList();
        Assert.Empty(reads);
    }

    [Theory]
    [InlineData("/api/v1/products")]
    [InlineData("/api/v1/ai/status")]
    public async Task Catalog_and_ai_status_are_cached_by_browser_and_not_limited_like_reads(string path)
    {
        // Каждая страница кабинета спрашивает каталог и статус ИИ: 200 открытий страниц за минуту с одного адреса — без 429
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        var client = api.CreateClient();
        for (var i = 0; i < 200; i++)
        {
            var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(60), response.Headers.CacheControl?.MaxAge);
        }
    }
}
