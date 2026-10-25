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
}
