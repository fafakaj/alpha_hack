using System.Collections.Concurrent;
using System.Net;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Infrastructure;
using AlfaVovremya.Infrastructure.External;
using Microsoft.Extensions.DependencyInjection;
using Polly.CircuitBreaker;

namespace AlfaVovremya.Application.Tests;

/// <summary>
/// Устойчивость вызовов внешних источников — на настоящей регистрации HttpClient из DI, вместо сети — заглушка.
/// У каждого источника свой предохранитель; POST в БКИ без ключа идемпотентности не повторяется:
/// полный запрос отражается в кредитной истории, повтор оставил бы клиенту лишний запрос.
/// </summary>
public sealed class ExternalResilienceTests
{
    private const string Inn = "7704301663";

    [Fact]
    public async Task Bureau_post_is_not_retried_while_get_sources_are()
    {
        var stub = new StubSources { ["egrul"] = HttpStatusCode.ServiceUnavailable, ["bki"] = HttpStatusCode.ServiceUnavailable };
        var gateway = Build(stub).GetRequiredService<IBorrowerDataGateway>();

        var result = await gateway.CollectMissingAsync(Inn, PartialSnapshot.Empty, BureauRequestKind.Full, TestContext.Current.CancellationToken);

        Assert.Contains(EnrichmentSources.Bureau, result.Unavailable);
        Assert.Equal(3, stub.Calls("egrul")); // GET: попытка и два повтора
        Assert.Equal(1, stub.Calls("bki")); // POST без ключа: одна попытка
    }

    [Fact]
    public async Task Post_with_idempotency_key_is_retried()
    {
        var stub = new StubSources { ["bki"] = HttpStatusCode.ServiceUnavailable };
        var http = Build(stub).GetRequiredService<IHttpClientFactory>().CreateClient(nameof(IBorrowerDataGateway));

        using var request = new HttpRequestMessage(HttpMethod.Post, "bki/reports") { Content = new StringContent("{}") };
        request.Headers.Add("Idempotency-Key", "app-1/bki");
        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(3, stub.Calls("bki"));
    }

    [Fact]
    public async Task Broken_registry_does_not_open_circuit_for_other_sources()
    {
        var stub = new StubSources { ["egrul"] = HttpStatusCode.ServiceUnavailable };
        var services = Build(stub);
        var gateway = services.GetRequiredService<IBorrowerDataGateway>();
        var ct = TestContext.Current.CancellationToken;

        // Ответы ЕГРЮЛ с ошибкой размыкают его предохранитель: следующий вызов до источника не доходит
        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<ExternalSourceUnavailableException>(() => gateway.FindRegistrationAsync(Inn, ct));
        var registryCalls = stub.Calls("egrul");
        await Assert.ThrowsAsync<ExternalSourceUnavailableException>(() => gateway.FindRegistrationAsync(Inn, ct));
        Assert.Equal(registryCalls, stub.Calls("egrul"));

        // РКО на том же хосте отвечает дальше: его предохранитель свой
        await Assert.ThrowsAsync<ExternalSourceUnavailableException>(() => gateway.GetAccountProfileAsync(Inn, ct));
        Assert.Equal(1, stub.Calls("rko"));

        // Состояния для /metrics: разомкнут только ЕГРЮЛ
        var states = services.GetRequiredService<ExternalCircuits>().Snapshot().ToDictionary();
        Assert.Equal(CircuitState.Open, states["egrul"]);
        Assert.Equal(CircuitState.Closed, states["rko"]);
        Assert.Equal(CircuitState.Closed, states["bki"]);

        // J11-R5: попытки по источникам; метка — источник, а не путь с ИНН
        var calls = services.GetRequiredService<ExternalCircuits>().Calls();
        Assert.Equal(registryCalls, calls.Single(c => c is { Source: "egrul", Result: "error" }).Count);
        Assert.Equal(1, calls.Single(c => c is { Source: "rko", Result: "refused" }).Count);
        Assert.All(calls, c => Assert.Contains(c.Source, ExternalCircuits.Sources));
    }

    private static ServiceProvider Build(StubSources stub)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddExternalSources("http://mock-external/").ConfigurePrimaryHttpMessageHandler(() => stub);
        return services.BuildServiceProvider();
    }

    /// <summary>Источник — первый сегмент пути, как в mock-external. Не заданный источник отвечает 404 (без повтора).</summary>
    private sealed class StubSources : HttpMessageHandler, IEnumerable<KeyValuePair<string, HttpStatusCode>>
    {
        private readonly Dictionary<string, HttpStatusCode> _answers = [];
        private readonly ConcurrentDictionary<string, int> _calls = new();

        public HttpStatusCode this[string source]
        {
            set => _answers[source] = value;
        }

        public int Calls(string source) => _calls.GetValueOrDefault(source);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var source = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)[0];
            _calls.AddOrUpdate(source, 1, (_, n) => n + 1);
            return Task.FromResult(new HttpResponseMessage(_answers.GetValueOrDefault(source, HttpStatusCode.NotFound)));
        }

        public IEnumerator<KeyValuePair<string, HttpStatusCode>> GetEnumerator() => _answers.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
