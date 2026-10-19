using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Application.Ai;

public sealed record ChatTurn(string Role, string Content);

public sealed record AssistantStep(string Tool, string Label);

public sealed record AssistantReply(string Text, string Mode, string? Model, IReadOnlyList<AssistantStep> Steps, IReadOnlyList<AssistantAction> Actions);

/// <summary>
/// Кредитный ассистент предпринимателя: LLM с открытыми весами выбирает инструменты (tool calling),
/// инструменты берут данные из того же конвейера и движка решений. Если LLM недоступна или ошиблась,
/// отвечает детерминированный режим правил — основной сценарий от ИИ не зависит.
/// </summary>
public sealed partial class CreditAssistant(
    ILlmClient llm,
    IEnumerable<IAssistantTool> tools,
    Companies.CompanyInsightsService companies,
    TimeProvider clock,
    ILogger<CreditAssistant> logger)
{
    private const int MaxRounds = 4;
    private const int MaxToolCallsPerRound = 3;
    private const int MaxHistory = 8;
    private const int MaxMessageLength = 1000;

    private readonly IReadOnlyDictionary<string, IAssistantTool> _tools = tools.ToDictionary(t => t.Name);

    public async Task<AssistantReply> AskAsync(string inn, string message, IReadOnlyList<ChatTurn> history, CancellationToken ct)
    {
        var question = Trim(message);
        if (question.Length == 0) return new AssistantReply("Напишите вопрос — например, «хватит ли денег на зарплату в ноябре?»", "rules", null, [], []);

        var company = await companies.GetProfileAsync(inn, ct);
        var ctx = new AssistantContext(company.Registration.Inn, company.Registration.Name);

        if (await llm.IsAvailableAsync(ct))
        {
            try
            {
                return await AskLlmAsync(ctx, question, history, ct);
            }
            catch (Exception ex) when (ex is LlmUnavailableException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning("LLM не справилась, переключаемся на правила: {Error}", ex.Message);
            }
        }
        return await AskRulesAsync(ctx, question, ct);
    }

    private async Task<AssistantReply> AskLlmAsync(AssistantContext ctx, string question, IReadOnlyList<ChatTurn> history, CancellationToken ct)
    {
        var messages = new List<LlmMessage> { LlmMessage.System(SystemPrompt(ctx)) };
        foreach (var turn in history.TakeLast(MaxHistory))
        {
            // Из истории принимаем только реплики пользователя и ассистента; системные и tool-сообщения клиент подделать не может
            if (turn.Role == "user") messages.Add(LlmMessage.User(Trim(turn.Content)));
            else if (turn.Role == "assistant") messages.Add(LlmMessage.Assistant(Trim(turn.Content)));
        }
        messages.Add(LlmMessage.User(question));

        var definitions = _tools.Values
            .Select(t => new LlmToolDefinition(t.Name, t.Description, JsonDocument.Parse(t.ParametersSchema).RootElement))
            .ToList();
        var steps = new List<AssistantStep>();
        var actions = new List<AssistantAction>();

        for (var round = 0; round < MaxRounds; round++)
        {
            var response = await llm.ChatAsync(messages, definitions, ct);
            if (response.ToolCalls.Count == 0)
            {
                var text = LlmText.Clean(response.Content);
                if (text.Length == 0) throw new LlmUnavailableException("Пустой ответ модели");
                return new AssistantReply(text, "llm", llm.Model, steps, Distinct(actions));
            }

            messages.Add(LlmMessage.Assistant(response.Content, response.ToolCalls));
            foreach (var call in response.ToolCalls.Take(MaxToolCallsPerRound))
            {
                if (!_tools.TryGetValue(call.Name, out var tool))
                {
                    messages.Add(LlmMessage.Tool(call.Name, "{\"error\":\"нет такого инструмента\"}"));
                    continue;
                }
                var result = await tool.ExecuteAsync(ctx, call.Arguments, ct);
                steps.Add(new AssistantStep(tool.Name, result.Label));
                if (result.Action is not null) actions.Add(result.Action);
                messages.Add(LlmMessage.Tool(call.Name, result.Json));
            }
        }
        throw new LlmUnavailableException("Модель не завершила ответ за отведённое число шагов");
    }

    private string SystemPrompt(AssistantContext ctx) => $"""
        Ты — кредитный ассистент Альфа-Банка для малого бизнеса в кабинете «Альфа Вовремя».
        Клиент: {ctx.CompanyName}. Сегодня {DateOnly.FromDateTime(clock.GetLocalNow().DateTime).ToString("d MMMM yyyy", CultureInfo.GetCultureInfo("ru-RU"))}.
        Правила:
        - Отвечай по-русски, коротко (до 5 предложений), простым языком, без банковского жаргона.
        - Любые цифры (суммы, ставки, даты, лимиты) бери ТОЛЬКО из результатов инструментов. Не выдумывай.
        - Не обещай одобрение: решение принимает банк, ты называешь предварительную оценку симулятора.
        - Ты не можешь отправлять заявки, подписывать договоры или менять решения. Можешь подготовить черновик — клиент отправит его сам.
        - Если вопрос не про финансы бизнеса клиента и продукты банка — вежливо скажи, что помогаешь только с этим.
        - Суммы пиши в рублях с разделителями тысяч, например «450 000 ₽» или «1,6 млн ₽».
        /no_think
        """;

    // ---------- Режим правил: тот же набор инструментов, выбор по ключевым словам ----------

    private async Task<AssistantReply> AskRulesAsync(AssistantContext ctx, string question, CancellationToken ct)
    {
        var q = question.ToLowerInvariant();
        var steps = new List<AssistantStep>();
        var actions = new List<AssistantAction>();

        async Task<JsonElement> Run(string toolName, object? args = null)
        {
            var tool = _tools[toolName];
            var element = JsonSerializer.SerializeToElement(args ?? new { });
            var result = await tool.ExecuteAsync(ctx, element, ct);
            steps.Add(new AssistantStep(tool.Name, result.Label));
            if (result.Action is not null) actions.Add(result.Action);
            return JsonDocument.Parse(result.Json).RootElement;
        }

        string text;
        if (Has(q, "заявк", "статус", "рассмотр", "одобрил", "где мо"))
        {
            var apps = await Run("get_my_applications");
            text = apps.GetArrayLength() == 0
                ? "У вас пока нет заявок. Могу посчитать условия или подготовить черновик — назовите цель и сумму."
                : string.Join("\n", apps.EnumerateArray().Take(3).Select(a =>
                    $"• {a.GetProperty("number").GetString()} — {a.GetProperty("product").GetString()} на {Rub(a.GetProperty("amount").GetDecimal())}: {a.GetProperty("status").GetString()}" +
                    (a.TryGetProperty("nextStep", out var n) && n.ValueKind == JsonValueKind.String ? $". Что сделать: {n.GetString()}." : ".")));
        }
        else if (Has(q, "почему", "отказ", "причин"))
        {
            var apps = await Run("get_my_applications");
            var withDecision = apps.EnumerateArray().FirstOrDefault(a => a.TryGetProperty("decision", out var d) && d.ValueKind == JsonValueKind.Object);
            if (withDecision.ValueKind == JsonValueKind.Undefined)
            {
                text = "По вашим заявкам решения пока нет.";
            }
            else
            {
                var d = withDecision.GetProperty("decision");
                var factors = d.GetProperty("topFactors").EnumerateArray().Select(f => $"{(f.GetProperty("effect").GetString() == "плюс" ? "+" : "−")} {f.GetProperty("text").GetString()}");
                var advice = d.GetProperty("advice").EnumerateArray().Select(a => a.GetString()).FirstOrDefault();
                text = $"По заявке {withDecision.GetProperty("number").GetString()} главное: {string.Join("; ", factors)}." + (advice is null ? "" : $" Что можно сделать: {advice}");
            }
        }
        else if (ExtractAmount(q) is { } amount)
        {
            var product = GuessProduct(q, amount);
            var d = await Run("simulate_loan", new { product, amount, umbrella = Has(q, "поручит", "мсп", "госпрограм") });
            text = DescribeDecision(d, amount);
            if (Has(q, "оформ", "подать", "подай", "заявку", "хочу")) await Run("prepare_application", new { product, amount });
        }
        else if (Has(q, "хватит", "разрыв", "денег", "зарплат", "налог", "остат", "прогноз"))
        {
            var c = await Run("get_cashflow_forecast");
            if (c.GetProperty("gap").ValueKind == JsonValueKind.Null)
            {
                text = "По прогнозу на 60 дней разрывов не видно: поступлений хватает на все регулярные платежи.";
            }
            else
            {
                var gap = c.GetProperty("gap");
                text = $"Через {gap.GetProperty("daysAhead").GetInt32()} дн. ({gap.GetProperty("date").GetString()}) может не хватить около {Rub(gap.GetProperty("shortage").GetDecimal())}: " +
                       $"в это время по графику {string.Join(", ", gap.GetProperty("payments").EnumerateArray().Select(p => p.GetString()!.ToLowerInvariant()))}.";
                if (c.GetProperty("bankOffer") is { ValueKind: JsonValueKind.Object } offer)
                    text += $" Банк уже рассчитал овердрафт на {Rub(offer.GetProperty("amount").GetDecimal())} — проценты только за дни в минусе.";
            }
        }
        else if (Has(q, "продукт", "какой кредит", "что есть", "варианты", "услов"))
        {
            await Run("list_products");
            text = "Есть четыре варианта: овердрафт — закрыть кассовый разрыв; экспресс-кредит до 5 млн без залога; кредит на развитие до 30 млн; инвестиционный под залог до 150 млн. Назовите цель и сумму — посчитаю условия.";
        }
        else
        {
            text = "Я помогаю с финансами бизнеса: могу проверить, хватит ли денег в ближайшие два месяца, посчитать условия кредита («сколько дадут на 2 млн?»), рассказать о статусе заявки и объяснить решение банка.";
        }
        return new AssistantReply(text, "rules", null, steps, Distinct(actions));
    }

    private static string DescribeDecision(JsonElement d, decimal amount)
    {
        var outcome = d.GetProperty("outcome").GetString();
        var rate = d.TryGetProperty("rate", out var r) && r.ValueKind == JsonValueKind.Number ? $" под {r.GetDecimal() * 100:0.#}%" : "";
        var payment = d.TryGetProperty("monthlyPayment", out var p) && p.ValueKind == JsonValueKind.Number ? $", платёж около {Rub(p.GetDecimal())} в месяц" : "";
        var advice = d.GetProperty("advice").EnumerateArray().Select(a => a.GetString()).FirstOrDefault();
        return outcome switch
        {
            "Approved" => $"Предварительно на {Rub(amount)} одобрение вероятно{rate}{payment}. Это оценка симулятора, окончательно решает банк после подачи заявки.",
            "CounterOffer" => $"На {Rub(amount)} сейчас не хватает лимита — банк может предложить {Rub(d.GetProperty("offeredAmount").GetDecimal())}{rate}{payment}. {advice}",
            "ManualReview" => $"Сумма {Rub(amount)} выше автоматического лимита — заявку посмотрит кредитный аналитик{rate}. {advice}",
            _ => $"Сейчас на таких условиях одобрение маловероятно. {advice ?? string.Join(" ", d.GetProperty("stopFactors").EnumerateArray().Select(s => s.GetString()))}",
        };
    }

    private static string GuessProduct(string q, decimal amount)
    {
        if (Has(q, "залог", "недвиж", "цех", "модерниз")) return "SECURED";
        if (Has(q, "разрыв", "зарплат", "налог", "овердрафт")) return "OVERDRAFT";
        if (amount > 5_000_000 || Has(q, "точк", "транспорт", "развит", "расшир")) return amount > 30_000_000 ? "SECURED" : "GROWTH";
        return "EXPRESS";
    }

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s*(млн|миллион|тыс|к\b)?", RegexOptions.IgnoreCase)]
    private static partial Regex AmountPattern();

    internal static decimal? ExtractAmount(string q)
    {
        var m = AmountPattern().Match(q);
        if (!m.Success || !decimal.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var n)) return null;
        var unit = m.Groups[2].Value.ToLowerInvariant();
        var value = unit.StartsWith("млн") || unit.StartsWith("миллион") ? n * 1_000_000 : unit is "тыс" or "к" ? n * 1_000 : n;
        return value >= 50_000 ? value : null;
    }

    private static bool Has(string q, params string[] words) => words.Any(w => q.Contains(w, StringComparison.Ordinal));

    private static string Rub(decimal v) => v >= 1_000_000
        ? $"{v / 1_000_000:0.##} млн ₽".Replace('.', ',')
        : $"{Math.Round(v):N0} ₽".Replace(',', ' ');

    private static string Trim(string s)
    {
        var t = new string(s.Where(c => !char.IsControl(c) || c == '\n').ToArray()).Trim();
        return t.Length > MaxMessageLength ? t[..MaxMessageLength] : t;
    }

    private static List<AssistantAction> Distinct(List<AssistantAction> actions) =>
        actions.GroupBy(a => a.Kind + a.Label).Select(g => g.Last()).Take(3).ToList();
}
