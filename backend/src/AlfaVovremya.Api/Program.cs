using System.Globalization;
using System.Net;
using System.Threading.RateLimiting;
using AlfaVovremya.Api;
using AlfaVovremya.Application;
using AlfaVovremya.Infrastructure;
using AlfaVovremya.Infrastructure.Observability;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.OpenApi;
using Scalar.AspNetCore;

// Тексты для клиента (причины решения, факты из источников) — по-русски: «46 000 ₽», «22,4 млн».
// Машинные форматы (JSON, разбор чисел) от культуры не зависят
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("ru-RU");

// Healthcheck контейнера: в образе aspnet нет curl, поэтому проверку делает сам процесс (docker-compose.yml → healthcheck)
if (args is ["--healthcheck", var healthUrl])
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    try
    {
        return (await http.GetAsync(healthUrl)).IsSuccessStatusCode ? 0 : 1;
    }
    catch (HttpRequestException)
    {
        return 1;
    }
    catch (TaskCanceledException)
    {
        return 1;
    }
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddApplicationLayer();
builder.Services.AddPilotDocumentReader();
builder.Services.AddPilotModelRouting(builder.Configuration);
var surfaces = HostSurfaces.From(builder.Configuration);
builder.AddTelemetry(surfaces);
builder.Services.AddInfrastructure(builder.Configuration, runWorker: surfaces.Worker, runJobs: surfaces.Jobs,
    measureBucket: surfaces.ServiceName == "api");
builder.Services.AddScoped<DemoData>();
builder.Services.AddScoped<CollectionStore>();
builder.Services.AddScoped<CollectionCommands>();
if (surfaces.Worker && builder.Configuration.GetValue("Pipeline:RunWorker", true))
    builder.Services.AddHostedService<CollectionReminders>();
// Базу готовит либо сам процесс при старте (IDE, тесты), либо отдельный запуск --migrate (compose)
if (surfaces.Api && builder.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    builder.Services.AddHostedService<DemoSeeder>();
    builder.Services.AddHostedService<FeedSeeder>();
}
builder.Services.AddHttpContextAccessor();
builder.Services.ConfigureHttpClientDefaults(client => client.AddHttpMessageHandler<ExternalRequestIdHandler>());
builder.Services.AddTransient<ExternalRequestIdHandler>();
builder.Services.AddHttpClient();

builder.Services.ConfigureHttpJsonOptions(o => Json.Configure(o.SerializerOptions));
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = context =>
{
    RequestIdMiddleware.AddTraceId(context);
    RequestBodyLimit.Describe(context);
});
// Ошибки привязки запроса (битый JSON, неверный enum) тоже уходят в problem+json, а не пустым 400
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
builder.Services.AddExceptionHandler<ProblemExceptionHandler>();
builder.AddRequestBodyLimit();
// Один контракт в двух версиях формата: 3.1 — основной, 3.0 — для инструментов, которые 3.1 не читают (J6-R5)
builder.Services.AddOpenApi("v1", o => DescribeContract(o, OpenApiSpecVersion.OpenApi3_1));
builder.Services.AddOpenApi("v1-3.0", o => DescribeContract(o, OpenApiSpecVersion.OpenApi3_0));

static void DescribeContract(Microsoft.AspNetCore.OpenApi.OpenApiOptions o, OpenApiSpecVersion version)
{
    o.OpenApiVersion = version;
    o.AddDocumentTransformer((doc, _, _) =>
    {
        doc.Info.Title = "Альфа Вовремя — API кредитного конвейера МСБ";
        doc.Info.Version = "v1";
        doc.Info.Description = "Прототип для Альфа Хак 2026. Кабинет клиента — bearer-токен компании (POST /api/v1/companies/{inn}/session по паролю, у демо-компаний — пароль стенда): методы /companies/{inn}/… без токена — 401, с токеном другой компании — 403. Бэк-офис — bearer-токен сотрудника (POST /api/v1/backoffice/login). Внешние системы — mock-external.";
        doc.Components ??= new OpenApiComponents();
        doc.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        doc.Components.SecuritySchemes[OpenApiBearer] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            Description = "Токен на 8 часов (accessToken): сотрудника банка — из POST /api/v1/backoffice/login, компании — из POST /api/v1/companies/{inn}/session, агента — из POST /api/v1/agent/login",
        };
        return Task.CompletedTask;
    });
    // Методы бэк-офиса (RequireAuthorization) требуют токен — в контракте это видно по security
    o.AddOperationTransformer((operation, context, _) =>
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAuthorizeData>().Any() && !metadata.OfType<IAllowAnonymous>().Any())
        {
            operation.Security ??= [];
            operation.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(OpenApiBearer, context.Document)] = [] });
        }
        return Task.CompletedTask;
    });
}

var allowedOrigins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:5173"];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(allowedOrigins)
    .WithMethods("GET", "POST", "PUT")
    .WithHeaders("Content-Type", "Idempotency-Key", "X-Demo-User", "Authorization", RequestIdMiddleware.Header)
    .WithExposedHeaders(RequestIdMiddleware.Header)));

builder.Services.AddBackofficeAuth();
builder.Services.AddClientAuth();
builder.Services.AddAgentAuth();
builder.Services.AddScoped<AgentAutonomyService>();

// Защита от перебора и автоматизации: отправка заявок и симулятор
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Отказ — тоже problem+json, как остальные ошибки API (в контракте OpenAPI он описан так же)
    o.OnRejected = async (context, ct) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        await context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>().TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context.HttpContext,
            ProblemDetails = { Status = StatusCodes.Status429TooManyRequests, Title = "Слишком много запросов", Detail = "Повторите чуть позже" },
        });
    };
    o.AddPolicy("submissions", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimits:SubmissionsPerMinute", 20), Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("assistant", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
    // Методы без входа на адрес. Эксперты на общем стенде приходят с одного адреса (127.0.0.1 за nginx), поэтому запас большой
    var reads = builder.Configuration.GetValue("RateLimits:ReadsPerMinute", 600);
    o.AddPolicy("reads", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = reads, Window = TimeSpan.FromMinutes(1) }));
    // Каталог и статус ИИ спрашивает каждая страница; ответ дешёвый и кэшируется браузером на минуту
    var catalog = builder.Configuration.GetValue("RateLimits:CatalogPerMinute", 1200);
    o.AddPolicy("catalog", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = catalog, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("simulations", ctx => RateLimitPartition.GetFixedWindowLimiter(
        $"{ctx.Connection.RemoteIpAddress}|{ctx.Request.RouteValues["inn"]}",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) }));
    // Запрос доступа агента: лимит на агента, а не на адрес — перебор ИНН упирается в него с любого адреса (P2)
    var mandates = builder.Configuration.GetValue("RateLimits:MandatesPerMinute", 20);
    o.AddPolicy("mandates", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = mandates, Window = TimeSpan.FromMinutes(1) }));
    // Кабинет компании: лимит на адрес и ИНН — кабинеты разных компаний демо не делят один лимит (RateLimits:ClientPerMinute)
    var client = builder.Configuration.GetValue("RateLimits:ClientPerMinute", 300);
    o.AddPolicy("client", ctx => RateLimitPartition.GetFixedWindowLimiter(
        $"{ctx.Connection.RemoteIpAddress}|{ctx.Request.RouteValues["inn"]}",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = client, Window = TimeSpan.FromMinutes(1) }));
    // Все попытки входа учитывает LoginLimit в общей БД.
});

// За nginx: реальный IP клиента — из X-Forwarded-For (иначе rate limit считал бы всех одним клиентом).
// Заголовку верим только от прокси из ForwardedHeaders:KnownNetworks — в compose это адрес nginx (WEB_PROXY_IP).
// Любой другой адрес (в том числе соседние частные сети) заголовок подставить не может. Берём одно (последнее) значение.
var trustedNetworks = builder.Configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [];
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
    foreach (var network in trustedNetworks)
        o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
});

var app = builder.Build();

app.UseForwardedHeaders();
app.UseMiddleware<RequestIdMiddleware>();
app.UseExceptionHandler();
app.UseRequestBodyLimit();
// Пустые ответы с ошибкой (401 и 403 схемы bearer, 404 без тела) — тоже problem+json
app.UseStatusCodePages();
app.Use(async (context, next) =>
{
    // Перед отправкой, а не сразу: обработчик ошибок очищает заголовки, а ответы с ошибкой тоже должны их нести
    context.Response.OnStarting(() =>
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        if (!context.Request.Path.StartsWithSegments("/docs"))
            headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
        return Task.CompletedTask;
    });
    await next();
});
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

if (surfaces.Api)
{
    app.MapOpenApi("/openapi/{documentName}.json");
    app.MapApiDocsBrand();
    app.MapScalarApiReference("/docs", o => o.WithTitle("Альфа Вовремя API").AddDocument("v1").WithAlfaBrand());
    app.MapApi(surfaces);
}
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });
// Метрики для Prometheus: очередь конвейера, dead letter, предохранители источников, решения по исходам.
// Как /health — вне /api: nginx веб-контейнера проксирует только /api/, наружу метрики не попадают
app.MapGet("/metrics", async (OpsMetricsCollector metrics, CancellationToken ct) =>
        Results.Text(PrometheusText.Write(await metrics.CollectAsync(ct)), PrometheusText.ContentType))
    .ExcludeFromDescription();

if (args is ["--import-postgres"]) return await Migration.ImportPostgresAsync(app.Services);
if (args is ["--init-pilot-ledger"])
{
    app.Services.GetRequiredService<AlfaVovremya.Infrastructure.Collection.PilotModelLedger>().Initialize();
    return 0;
}
if (args.Length > 0 && args[0] == "--reconcile-pilot-tokens")
{
    if (args is not [_, var attempt, var route, var input, var output] || !Guid.TryParse(attempt, out var id) ||
        !int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out var prompt) ||
        !int.TryParse(output, NumberStyles.None, CultureInfo.InvariantCulture, out var completion)) return 2;
    return app.Services.GetRequiredService<AlfaVovremya.Infrastructure.Collection.PilotModelLedger>()
        .ReconcileTokensVerified(id, route, prompt, completion) ? 0 : 1;
}
if (args is ["--pilot-budget"])
{
    var ledger = app.Services.GetRequiredService<AlfaVovremya.Infrastructure.Collection.PilotModelLedger>();
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(ledger.ReadBudget()));
    return 0;
}
if (args.Length > 0 && args[0] == "--reconcile-pilot-charge")
{
    if (args is not [_, var attempt, var receipt, var amount] || !Guid.TryParse(attempt, out var id)
        || !decimal.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rubles))
    {
        Console.Error.WriteLine("--reconcile-pilot-charge <attempt-id> <verified-provider-receipt> <amount-rub>");
        return 2;
    }
    return app.Services.GetRequiredService<AlfaVovremya.Infrastructure.Collection.PilotModelLedger>()
        .ReconcileVerified(id, receipt, rubles) ? 0 : 1;
}
if (args is ["--backup-s3", var backupDirectory]) return await Migration.BackupAsync(app.Services, backupDirectory, false);
if (args is ["--restore-s3", var restoreDirectory]) return await Migration.BackupAsync(app.Services, restoreDirectory, true);
if (args is [Migration.SnapshotsArgument, .. var archiveArgs]) return await Migration.ArchiveSnapshotsAsync(app.Services, archiveArgs);
if (args is [Migration.Argument]) return await Migration.RunAsync(app.Services);
if (args is [Migration.DocumentsArgument, .. var documentArgs]) return await Migration.MoveDocumentsAsync(app.Services, documentArgs);

app.Run();
return 0;

public partial class Program
{
    private const string OpenApiBearer = "Bearer";
}
