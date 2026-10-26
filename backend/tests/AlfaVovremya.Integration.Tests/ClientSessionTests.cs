using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AlfaVovremya.TestKit;
using Microsoft.AspNetCore.Authorization;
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

    [Theory]
    [InlineData("1234567890", HttpStatusCode.UnprocessableEntity)] // контрольная сумма не сходится
    [InlineData("7707083893", HttpStatusCode.NotFound)] // ИНН верный, но такой компании у источников нет
    public async Task Session_is_issued_only_for_existing_company(string inn, HttpStatusCode expected)
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var client = api.CreateClient();

        Assert.Equal(expected, (await client.PostAsync($"/api/v1/companies/{inn}/session", null, Ct)).StatusCode);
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
            .Where(e => !e.RoutePattern.RawText!.EndsWith("/session", StringComparison.Ordinal))
            .Where(e => e.Metadata.GetOrderedMetadata<IAuthorizeData>().All(a => a.Policy != "Client"))
            .Select(e => e.RoutePattern.RawText)
            .ToList();
        Assert.Empty(open);
    }
}
