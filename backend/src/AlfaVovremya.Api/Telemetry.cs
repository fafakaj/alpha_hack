using AlfaVovremya.Infrastructure.Observability;
using Microsoft.Extensions.Logging.Console;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace AlfaVovremya.Api;

/// <summary>Трассы и метрики OpenTelemetry — если задан Otel:Endpoint (профиль obs). Без него стенд работает как раньше.</summary>
public static class Telemetry
{
    public static void AddTelemetry(this WebApplicationBuilder builder, HostSurfaces surfaces)
    {
        if (builder.Configuration.GetValue("Logging:MaskedJson", false))
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole(o => o.FormatterName = MaskedJsonFormatter.FormatterName).AddConsoleFormatter<MaskedJsonFormatter, ConsoleFormatterOptions>();
        }
        var endpoint = builder.Configuration["Otel:Endpoint"];
        if (string.IsNullOrWhiteSpace(endpoint)) return;
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(surfaces.Api ? "api" : "worker"))
            .WithTracing(t => t
                .AddSource(Tracing.SourceName, "Npgsql")
                .AddAspNetCoreInstrumentation(o => o.Filter = context => !context.Request.Path.StartsWithSegments("/health") && !context.Request.Path.StartsWithSegments("/metrics"))
                // Адреса источников содержат ИНН: в спан — только имя источника
                .AddHttpClientInstrumentation(o => o.EnrichWithHttpRequestMessage = (activity, request) =>
                {
                    var source = request.RequestUri?.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                    activity.DisplayName = $"{request.Method} {source}";
                    activity.SetTag("url.full", $"{request.RequestUri?.Scheme}://{request.RequestUri?.Authority}/{source}/…");
                })
                .AddOtlpExporter(o => o.Endpoint = new Uri(endpoint)))
            .WithMetrics(m => m
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddMeter("Npgsql", "System.Runtime", ExternalRequestIdHandler.MeterName)
                .AddOtlpExporter(o => o.Endpoint = new Uri(endpoint)));
    }
}
