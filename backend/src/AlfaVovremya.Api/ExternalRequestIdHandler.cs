using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace AlfaVovremya.Api;

internal sealed class ExternalRequestIdHandler(IHttpContextAccessor context, IConfiguration config) : DelegatingHandler
{
    internal const string MeterName = "AlfaVovremya.External";
    private static readonly Meter Meter = new(MeterName);
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("external.request.duration", "s");
    private readonly Uri _gateway = new(config["External:BaseUrl"] ?? "http://localhost:5080/");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is not { } uri || !_gateway.IsBaseOf(uri))
            return await base.SendAsync(request, cancellationToken);

        if (context.HttpContext is { } http)
            request.Headers.TryAddWithoutValidation(RequestIdMiddleware.Header, http.TraceIdentifier);

        var source = uri.Segments.ElementAtOrDefault(1)?.TrimEnd('/');
        if (source is not ("egrul" or "pb" or "girbo" or "rko" or "bki" or "registry" or "admin" or "health"))
            source = "other";
        var started = Stopwatch.GetTimestamp();
        var outcome = "error";
        try
        {
            var response = await base.SendAsync(request, cancellationToken);
            outcome = response.IsSuccessStatusCode ? "ok" : "error";
            return response;
        }
        finally
        {
            Duration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, new TagList { { "source", source }, { "outcome", outcome } });
        }
    }
}
