using System.Net;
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
}
