using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AlfaVovremya.Application.Ai;
using AlfaVovremya.Infrastructure.Ai;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Application.Tests;

public sealed class OllamaConcurrencyTests
{
    private sealed class SlowModel : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            Started.TrySetResult();
            await Finish.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { message = new { content = "Ответ" } }),
            };
        }
    }

    [Fact]
    // verifies: J8-R11
    public async Task J8_chat_and_schema_share_capacity_and_cancellation_releases_it()
    {
        using var model = new SlowModel();
        using var http = new HttpClient(model) { BaseAddress = new Uri("http://ollama.test") };
        var client = new OllamaLlmClient(http, Options.Create(new AiOptions { MaxConcurrent = 1 }),
            TimeProvider.System, NullLogger<OllamaLlmClient>.Instance);
        var ct = TestContext.Current.CancellationToken;
        using var job = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var first = client.ChatAsync([], [], job.Token);
        await model.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.False(await client.IsAvailableAsync(ct));
        var excess = client.CompleteJsonAsync([], JsonSerializer.SerializeToElement(new { }), ct);
        await Assert.ThrowsAsync<LlmUnavailableException>(() => excess.WaitAsync(TimeSpan.FromSeconds(2), ct));
        Assert.Equal(1, model.Calls);
        await job.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        model.Finish.TrySetResult();
        Assert.Equal("Ответ", (await client.ChatAsync([], [], ct)).Content);
        Assert.Equal(2, model.Calls);
    }
}
