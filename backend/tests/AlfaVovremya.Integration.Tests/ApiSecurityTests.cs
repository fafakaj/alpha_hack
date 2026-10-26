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
        using var client = api.CreateClient();

        var response = await client.GetAsync($"/api/v1/demo/statements/{CoffeeInn}", TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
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
        using var client = api.CreateClient();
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
        using var client = api.CreateClient();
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
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/companies/7700000000");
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
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/companies/7700000000");
        request.Headers.TryAddWithoutValidation("X-Request-Id", "<script>alert(1)</script>");

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var id = response.Headers.GetValues("X-Request-Id").Single();
        Assert.Matches("^[0-9a-f]{32}$", id);
        Assert.Equal(id, problem.RootElement.GetProperty("traceId").GetString());
    }
}
