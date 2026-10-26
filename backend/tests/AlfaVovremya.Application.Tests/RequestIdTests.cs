using System.Diagnostics;
using System.Text.Json;
using AlfaVovremya.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Application.Tests;

/// <summary>Сквозной X-Request-Id: принять или создать, вернуть в ответе, положить в scope логов и в traceId problem+json.</summary>
public sealed class RequestIdTests
{
    [Fact]
    public async Task Incoming_request_id_is_kept_returned_and_put_into_log_scope()
    {
        var (context, response) = NewContext();
        context.Request.Headers[RequestIdMiddleware.Header] = "web-7f3a.42";
        var logger = new ScopeRecordingLogger();
        object? scopeDuringRequest = null;
        var middleware = new RequestIdMiddleware(c =>
        {
            scopeDuringRequest = logger.ActiveScope;
            return Task.CompletedTask;
        }, logger);

        await middleware.InvokeAsync(context);
        await response.StartAsync();

        Assert.Equal("web-7f3a.42", context.TraceIdentifier);
        Assert.Equal("web-7f3a.42", context.Response.Headers[RequestIdMiddleware.Header]);
        var scope = Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object>>>(scopeDuringRequest);
        Assert.Contains(new KeyValuePair<string, object>("CorrelationId", "web-7f3a.42"), scope);
        Assert.Null(logger.ActiveScope); // после запроса scope закрыт
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc\r\nfake log line")]
    [InlineData("слишком-по-русски")]
    public async Task Missing_or_unsafe_request_id_is_replaced_with_generated_one(string? incoming)
    {
        var (context, response) = NewContext();
        if (incoming is not null) context.Request.Headers[RequestIdMiddleware.Header] = incoming;

        await new RequestIdMiddleware(_ => Task.CompletedTask, new ScopeRecordingLogger()).InvokeAsync(context);
        await response.StartAsync();

        var generated = context.Response.Headers[RequestIdMiddleware.Header].ToString();
        Assert.Matches("^[0-9a-f]{32}$", generated);
        Assert.Equal(generated, context.TraceIdentifier);
    }

    [Fact]
    public void Too_long_request_id_is_not_trusted() =>
        Assert.NotEqual(new string('a', 65), RequestIdMiddleware.Resolve(new string('a', 65)));

    [Fact]
    public async Task Problem_details_trace_id_is_the_request_id_even_inside_a_trace()
    {
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddProblemDetails(o => o.CustomizeProblemDetails = RequestIdMiddleware.AddTraceId)
            .BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services, TraceIdentifier = "web-7f3a.42" };
        context.Response.Body = new MemoryStream();
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        using var activity = new Activity("запрос").Start(); // без замены traceId был бы id этой трассировки

        await services.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = { Status = StatusCodes.Status404NotFound, Title = "Не найдено" },
        });

        context.Response.Body.Position = 0;
        using var json = await JsonDocument.ParseAsync(context.Response.Body, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("web-7f3a.42", json.RootElement.GetProperty("traceId").GetString());
    }

    private static (DefaultHttpContext Context, StartableResponse Response) NewContext()
    {
        var context = new DefaultHttpContext();
        var response = new StartableResponse();
        context.Features.Set<IHttpResponseFeature>(response);
        return (context, response);
    }

    /// <summary>Ответ, у которого можно «начать» отправку: вызывает колбэки OnStarting, как настоящий сервер.</summary>
    private sealed class StartableResponse : HttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> _onStarting = [];

        public override void OnStarting(Func<object, Task> callback, object state) => _onStarting.Add((callback, state));

        public async Task StartAsync()
        {
            foreach (var (callback, state) in _onStarting) await callback(state);
        }
    }

    private sealed class ScopeRecordingLogger : ILogger<RequestIdMiddleware>
    {
        public object? ActiveScope { get; private set; }

        public IDisposable BeginScope<TState>(TState state) where TState : notnull
        {
            ActiveScope = state;
            return new Scope(this);
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
        }

        private sealed class Scope(ScopeRecordingLogger logger) : IDisposable
        {
            public void Dispose() => logger.ActiveScope = null;
        }
    }
}
