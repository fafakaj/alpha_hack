using System.Text.Json.Nodes;

namespace AlfaVovremya.Integration.Tests;

/// <summary>J6: контракт в репозитории — тот же, что отдаёт API. Разошлись — python scripts/export_openapi.py.</summary>
[Collection(PostgresCollection.Name)]
public sealed class OpenApiContractTests(PostgresFixture postgres)
{
    [Theory]
    [InlineData("v1", "openapi.json", "3.1")]
    [InlineData("v1-3.0", "openapi-3.0.json", "3.0")]
    // verifies: J6-R4 J6-R5
    public async Task J6_openapi_file_in_docs_equals_the_live_contract(string document, string file, string version)
    {
        await using var api = new ApiFactory(await ApiFactory.CreateDatabaseAsync(postgres));
        using var client = api.CreateClient();
        var live = JsonNode.Parse(await client.GetStringAsync($"/openapi/{document}.json", TestContext.Current.CancellationToken))!.AsObject();
        var saved = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(DocsApi(), file), TestContext.Current.CancellationToken))!.AsObject();
        // Адрес зависит от стенда, с которого выгружали
        live.Remove("servers");
        saved.Remove("servers");

        Assert.StartsWith(version, live["openapi"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(saved, live), $"docs/api/{file} разошёлся с API: python scripts/export_openapi.py");
    }

    /// <summary>Обе версии описывают одни и те же методы: 3.0 — формат, а не урезанный контракт.</summary>
    [Fact]
    // verifies: J6-R5
    public async Task J6_both_versions_describe_the_same_methods()
    {
        static IEnumerable<string> Methods(JsonNode doc) =>
            doc["paths"]!.AsObject().SelectMany(p => p.Value!.AsObject().Select(m => $"{m.Key} {p.Key}")).Order();

        var v31 = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(DocsApi(), "openapi.json"), TestContext.Current.CancellationToken))!;
        var v30 = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(DocsApi(), "openapi-3.0.json"), TestContext.Current.CancellationToken))!;
        Assert.Equal(Methods(v31), Methods(v30));
    }

    private static string DocsApi()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Path.Combine(dir.FullName, "docs", "api") is var path && Directory.Exists(path))
                return path;
        throw new DirectoryNotFoundException("docs/api не найден");
    }
}
