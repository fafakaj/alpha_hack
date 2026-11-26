using System.Globalization;
using System.Text.Json;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Offers;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Application.Ai;

/// <summary>Действие, которое ассистент предлагает в интерфейсе. Выполняет его только сам клиент кнопкой.</summary>
public sealed record AssistantAction(string Kind, string Label, IReadOnlyDictionary<string, string> Params);

public sealed record ToolResult(string Json, string Label, AssistantAction? Action = null);

public sealed record AssistantContext(string Inn, string CompanyName);

/// <summary>
/// Инструмент агента (Command). Все инструменты только читают данные или готовят черновик —
/// отправить заявку, подписать или изменить решение агент не может по построению.
/// </summary>
public interface IAssistantTool
{
    string Name { get; }
    string Description { get; }
    string ParametersSchema { get; }
    string Label { get; }
    Task<ToolResult> ExecuteAsync(AssistantContext ctx, JsonElement args, CancellationToken ct);
}

internal static class ToolJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize(object value) => JsonSerializer.Serialize(value, Options);

    public static string? Str(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static decimal? Num(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDecimal();
        return v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    public static bool Bool(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public static ProductCode? Product(JsonElement args, string name = "product") =>
        Enum.TryParse<ProductCode>(Str(args, name)?.Replace("_", ""), ignoreCase: true, out var p) ? p : null;

    public static string Schema(params (string Name, string Type, string Description, bool Required)[] props)
    {
        var properties = props.ToDictionary(
            p => p.Name,
            p => p.Type == "product"
                ? (object)new { type = "string", @enum = new[] { "OVERDRAFT", "EXPRESS", "GROWTH", "SECURED" }, description = p.Description }
                : new { type = p.Type, description = p.Description });
        return Serialize(new { type = "object", properties, required = props.Where(p => p.Required).Select(p => p.Name).ToArray() });
    }

    public static object DecisionBrief(Decision d, LoanRequest? request = null) => new
    {
        outcome = d.Outcome.ToString(),
        requestedAmount = request?.Amount,
        requestedTermMonths = request?.TermMonths,
        limit = d.Limit,
        rate = d.Offer?.Rate,
        monthlyPayment = d.Offer?.MonthlyPayment,
        offeredAmount = d.Offer?.Amount,
        alternatives = (d.Alternatives ?? []).Select(a => new { a.Title, a.Offer.Amount, a.Offer.TermMonths, a.Offer.Rate, a.Offer.MonthlyPayment }),
        topFactors = d.Reasons.Where(r => r.Points != 0).Take(4).Select(r => new { r.Text, effect = r.Points > 0 ? "плюс" : "минус" }),
        stopFactors = d.StopFactors,
        advice = d.Advice,
    };
}

public sealed class CashflowTool(CompanyInsightsService insights) : IAssistantTool
{
    public string Name => "get_cashflow_forecast";
    public string Description => "Прогноз остатка на расчётном счёте клиента на 60 дней: будет ли кассовый разрыв, когда, на сколько и что банк может предложить.";
    public string ParametersSchema => ToolJson.Schema();
    public string Label => "Смотрю прогноз денежного потока";

    public async Task<ToolResult> ExecuteAsync(AssistantContext ctx, JsonElement args, CancellationToken ct)
    {
        var insight = await insights.GetCashflowAsync(ctx.Inn, ct);
        var gap = insight.Forecast.Gap;
        var json = ToolJson.Serialize(new
        {
            balanceToday = insight.Forecast.History[^1].Balance,
            averageMonthlyIncome = Math.Round(insight.Forecast.AverageMonthlyTurnover),
            gap = gap is null ? null : new
            {
                date = gap.Date.ToString("d MMMM", CultureInfo.GetCultureInfo("ru-RU")),
                daysAhead = gap.DaysAhead,
                shortage = Math.Round(gap.Amount),
                worstDate = gap.WorstDate?.ToString("d MMMM", CultureInfo.GetCultureInfo("ru-RU")),
                recoveryDate = gap.RecoveryDate?.ToString("d MMMM", CultureInfo.GetCultureInfo("ru-RU")),
                payments = gap.Causes.Select(c => c.NameInSentence()).Distinct(),
            },
            // Овердрафт уже одобрен или выдан: разрыв закрыт им, второй лимит не нужен
            activeOverdraft = insight.ActiveOverdraft is { } od ? new { number = od.Number, limit = od.Amount } : null,
            bankOffer = insight.Offer is null ? null : new { product = "OVERDRAFT", amount = insight.Offer.Amount, coversGap = insight.Offer.CoversGap },
            offerNotice = insight.RadarNotice,
        });
        var action = insight.Offer is null
            ? null
            : new AssistantAction("apply", "Оформить овердрафт", new Dictionary<string, string>
            {
                ["product"] = "overdraft",
                ["amount"] = insight.Offer.Amount.ToString(CultureInfo.InvariantCulture),
                ["source"] = "radar",
            });
        return new ToolResult(json, Label, action);
    }
}

public sealed class SimulateTool(CompanyInsightsService insights) : IAssistantTool
{
    public string Name => "simulate_loan";
    public string Description => "Посчитать, одобрит ли банк кредит на заданных условиях (мягкая проверка, на кредитную историю не влияет): исход, лимит, ставка, платёж, факторы и советы.";
    public string ParametersSchema => ToolJson.Schema(
        ("product", "product", "OVERDRAFT — кассовый разрыв; EXPRESS — до 5 млн на любые цели; GROWTH — до 30 млн на развитие; SECURED — под залог до 150 млн", true),
        ("amount", "number", "Сумма в рублях", true),
        ("termMonths", "integer", "Срок в месяцах", false),
        ("umbrella", "boolean", "С поручительством Корпорации МСП", false),
        ("collateral", "boolean", "С залогом", false));
    public string Label => "Считаю условия в симуляторе";

    public async Task<ToolResult> ExecuteAsync(AssistantContext ctx, JsonElement args, CancellationToken ct)
    {
        var (product, request, error) = ParseRequest(args);
        if (error is not null) return new ToolResult(ToolJson.Serialize(new { error }), Label);
        var decision = await insights.SimulateAsync(ctx.Inn, request!, ct);
        var action = new AssistantAction("simulator", "Открыть в симуляторе", new Dictionary<string, string>
        {
            ["product"] = product!.Code.ToString().ToLowerInvariant(),
            ["amount"] = request!.Amount.ToString(CultureInfo.InvariantCulture),
            ["term"] = request.TermMonths.ToString(CultureInfo.InvariantCulture),
            ["umbrella"] = request.Umbrella ? "1" : "0",
        });
        return new ToolResult(ToolJson.Serialize(ToolJson.DecisionBrief(decision, request)), Label, action);
    }

    internal static (CreditProduct? Product, LoanRequest? Request, string? Error) ParseRequest(JsonElement args)
    {
        var code = ToolJson.Product(args);
        var amount = ToolJson.Num(args, "amount");
        if (code is null || amount is null or <= 0) return (null, null, "Нужны продукт и сумма");
        var product = ProductCatalog.Get(code.Value);
        var term = (int)(ToolJson.Num(args, "termMonths") ?? Math.Min(product.MaxTerm, Math.Max(product.MinTerm, 24)));
        var clampedAmount = Math.Clamp(amount.Value, product.MinAmount, product.MaxAmount);
        var collateral = ToolJson.Bool(args, "collateral") || product.Collateral == CollateralPolicy.Required;
        if (product.Collateral == CollateralPolicy.None) collateral = false;
        return (product, new LoanRequest(code.Value, clampedAmount, Math.Clamp(term, product.MinTerm, product.MaxTerm), collateral, ToolJson.Bool(args, "umbrella")), null);
    }
}

public sealed class ProductsTool : IAssistantTool
{
    public string Name => "list_products";
    public string Description => "Кредитные продукты банка для бизнеса: суммы, сроки, ставки, нужен ли залог, скорость решения.";
    public string ParametersSchema => ToolJson.Schema();
    public string Label => "Смотрю продукты банка";

    public Task<ToolResult> ExecuteAsync(AssistantContext ctx, JsonElement args, CancellationToken ct) =>
        Task.FromResult(new ToolResult(ToolJson.Serialize(ProductCatalog.All.Select(p => new
        {
            code = p.Code.ToString().ToUpperInvariant(),
            p.Name,
            p.Tagline,
            p.MinAmount,
            p.MaxAmount,
            termMonths = $"{p.MinTerm}–{p.MaxTerm}",
            rateFrom = p.BaseRate,
            collateral = p.Collateral.ToString(),
            p.DecisionTime,
        })), Label));
}

public sealed class ApplicationsTool(LoanApplicationService applications) : IAssistantTool
{
    public const string ToolName = "get_my_applications";

    public string Name => ToolName;
    public string Description => "Заявки клиента: номер, продукт, сумма, текущий статус, решение и что нужно сделать клиенту.";
    public string ParametersSchema => ToolJson.Schema();
    public string Label => "Проверяю ваши заявки";

    public async Task<ToolResult> ExecuteAsync(AssistantContext ctx, JsonElement args, CancellationToken ct)
    {
        var list = await applications.ListByCompanyAsync(ctx.Inn, ct);
        if (ToolJson.Bool(args, "trancheAdvice"))
        {
            var number = ToolJson.Str(args, "number");
            var matches = list.Where(a => number is null ? a.TrancheAdvice is not null : a.Number.ToString() == number)
                .Take(2).ToList();
            var explanation = matches.Count == 1 ? TrancheExplanation.For(matches[0]) : null;
            return new ToolResult(ToolJson.Serialize(new { explanation, ambiguous = matches.Count > 1 }), Label);
        }
        var json = ToolJson.Serialize(list.Take(5).Select(a => new
        {
            number = $"A-{a.Number}",
            product = ProductCatalog.Get(a.Product).Name,
            amount = a.Amount,
            status = StatusText(a.Status),
            decision = a.Decision is null ? null : ToolJson.DecisionBrief(a.Decision),
            nextStep = a.InfoRequest is { ByAnalyst: true } asked ? $"загрузить в карточке заявки документы, которые просит аналитик: {asked.What}" : NextStep(a.Status),
        }));
        var latest = list.FirstOrDefault();
        var action = latest is null ? null : new AssistantAction("application", $"Открыть заявку A-{latest.Number}", new Dictionary<string, string> { ["id"] = latest.Id.ToString() });
        return new ToolResult(json, Label, action);
    }

    internal static string StatusText(ApplicationStatus s) => s switch
    {
        ApplicationStatus.Draft => "агент готовит заявку, в банк она не отправлена",
        ApplicationStatus.AwaitingClient => "ждёт подтверждения клиента, в банк не отправлена",
        ApplicationStatus.Submitted or ApplicationStatus.Validation => "проверяем данные",
        ApplicationStatus.NeedInfo => "нужна информация от клиента",
        ApplicationStatus.Enrichment => "собираем сведения из ФНС и бюро кредитных историй",
        ApplicationStatus.Scoring => "считаем условия",
        ApplicationStatus.ManualReview => "у кредитного аналитика",
        ApplicationStatus.Approved => "одобрено, ждёт подписи клиента",
        ApplicationStatus.CounterOffer => "банк предложил другие условия",
        ApplicationStatus.Rejected => "отказ",
        ApplicationStatus.OfferAccepted => "условия приняты, нужно подписать",
        ApplicationStatus.Signing => "регистрируем договор",
        ApplicationStatus.Disbursed => "деньги на счёте",
        ApplicationStatus.Cancelled => "отменена",
        _ => s.ToString(),
    };

    internal static string? NextStep(ApplicationStatus s) => s switch
    {
        ApplicationStatus.AwaitingClient => "проверить условия, которые подготовил агент, и подтвердить или вернуть заявку",
        ApplicationStatus.NeedInfo => "загрузить выписку по счёту за 6 месяцев в карточке заявки",
        ApplicationStatus.Approved or ApplicationStatus.CounterOffer => "посмотреть условия и принять или отказаться",
        ApplicationStatus.OfferAccepted => "подписать договор в карточке заявки",
        _ => null,
    };
}

public sealed class PrepareApplicationTool : IAssistantTool
{
    public string Name => "prepare_application";
    public string Description => "Подготовить черновик заявки с параметрами, чтобы клиент проверил и отправил его сам. Сам ничего не отправляет.";
    public string ParametersSchema => ToolJson.Schema(
        ("product", "product", "Продукт", true),
        ("amount", "number", "Сумма в рублях", true),
        ("termMonths", "integer", "Срок в месяцах", false),
        ("purpose", "string", "Цель кредита своими словами", false));
    public string Label => "Готовлю черновик заявки";

    public Task<ToolResult> ExecuteAsync(AssistantContext ctx, JsonElement args, CancellationToken ct)
    {
        var (product, request, error) = SimulateTool.ParseRequest(args);
        if (error is not null) return Task.FromResult(new ToolResult(ToolJson.Serialize(new { error }), Label));
        var purpose = ToolJson.Str(args, "purpose");
        var p = new Dictionary<string, string>
        {
            ["product"] = product!.Code.ToString().ToLowerInvariant(),
            ["amount"] = request!.Amount.ToString(CultureInfo.InvariantCulture),
            ["term"] = request.TermMonths.ToString(CultureInfo.InvariantCulture),
            ["source"] = "manual",
        };
        if (!string.IsNullOrWhiteSpace(purpose)) p["purpose"] = purpose.Length > 100 ? purpose[..100] : purpose;
        var json = ToolJson.Serialize(new { prepared = true, product = product.Name, amount = request.Amount, termMonths = request.TermMonths, note = "Черновик готов. Клиент сам проверит данные и нажмёт «Отправить»." });
        return Task.FromResult(new ToolResult(json, Label, new AssistantAction("apply", $"Открыть заявку: {product.Name}", p)));
    }
}

/// <summary>Предложения банка — те же записи, что на странице «Предложения» (J1-R11).</summary>
public sealed class OffersTool(OfferService offers) : IAssistantTool
{
    public const string ToolName = "get_my_offers";

    public string Name => ToolName;
    public string Description => "Предварительные предложения банка клиенту: продукт, сумма, ставка, платёж, почему сейчас и до какого числа.";
    public string ParametersSchema => ToolJson.Schema();
    public string Label => "Смотрю предложения банка";

    public async Task<ToolResult> ExecuteAsync(AssistantContext ctx, JsonElement args, CancellationToken ct)
    {
        var list = await offers.ListForClientAsync(ctx.Inn, ct);
        var json = ToolJson.Serialize(list.Select(o => new
        {
            product = ProductCatalog.Get(o.Product).Name,
            amount = o.Amount,
            termMonths = o.TermMonths,
            rate = o.Rate,
            monthlyPayment = o.MonthlyPayment,
            why = o.Reasons,
            validUntil = o.ValidUntil.ToOffset(TimeSpan.FromHours(3)).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
        }));
        return new ToolResult(json, Label, list.Count == 0 ? null : new AssistantAction("offers", "Посмотреть предложения", new Dictionary<string, string>()));
    }
}
