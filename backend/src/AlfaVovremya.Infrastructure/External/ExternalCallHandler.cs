using System.Diagnostics;

namespace AlfaVovremya.Infrastructure.External;

/// <summary>
/// Каждая попытка вызова внешнего источника: номер запроса — в заголовок (его пишет журнал gateway-integration),
/// источник и исход — в /metrics (J11-R3, J11-R5). Стоит внутри повторов, поэтому повторы тоже видны.
/// </summary>
public sealed class ExternalCallHandler(ExternalCircuits circuits) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Activity.Current is { } activity && !request.Headers.Contains("X-Request-Id"))
            request.Headers.Add("X-Request-Id", activity.TraceId.ToString());
        var source = DependencyInjection.SourceOf(request);
        try
        {
            var response = await base.SendAsync(request, cancellationToken);
            circuits.Count(source, (int)response.StatusCode switch { < 400 => "ok", < 500 => "refused", _ => "error" });
            return response;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            circuits.Count(source, "no_answer");
            throw;
        }
    }
}
