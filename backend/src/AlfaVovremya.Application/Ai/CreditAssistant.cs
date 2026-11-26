using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AlfaVovremya.Domain.Common;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Application.Ai;

public sealed record ChatTurn(string Role, string Content);

public sealed record AssistantStep(string Tool, string Label);

public sealed record AssistantReply(string Text, string Mode, string? Model, IReadOnlyList<AssistantStep> Steps, IReadOnlyList<AssistantAction> Actions);

/// <summary>
/// Кредитный ассистент предпринимателя — Альфакот, отвечает от первого лица. Гибридная схема, рассчитанная на небольшую локальную модель на CPU:
/// 1) детерминированный роутер выбирает и выполняет инструменты (данные берутся из конвейера и движка решений);
/// 2) LLM с открытыми весами одним вызовом формулирует ответ строго по этим данным;
/// 3) если роутер не узнал вопрос — LLM сама выбирает инструменты (tool calling).
/// Без LLM тот же роутер отвечает шаблонами — основной сценарий от ИИ не зависит.
/// Независимые инструменты выполняются параллельно; любой текст модели проходит <see cref="AnswerGate"/> до показа клиенту.
/// </summary>
public sealed partial class CreditAssistant(
    ILlmClient llm,
    IEnumerable<IAssistantTool> tools,
    IAssistantToolRunner runner,
    AiGateMetrics metrics,
    Companies.CompanyInsightsService companies,
    TimeProvider clock,
    ILogger<CreditAssistant> logger)
{
    private const int MaxRounds = 3;
    private const int MaxToolCallsPerRound = 3;
    private const int MaxHistory = 6;
    private const int MaxMessageLength = 1000;

    private readonly IReadOnlyDictionary<string, IAssistantTool> _tools = tools.ToDictionary(t => t.Name);

    private sealed record ToolRun(string Name, JsonElement Result, AssistantStep Step, AssistantAction? Action);

    private sealed record PlannedCall(string Tool, object Args);

    public async Task<AssistantReply> AskAsync(string inn, string message, IReadOnlyList<ChatTurn> history, CancellationToken ct, Func<AssistantReply, Task>? preview = null)
    {
        var reply = await AnswerAsync(inn, message, history, ct, preview);
        metrics.Answered(reply.Mode);
        return reply;
    }

    private async Task<AssistantReply> AnswerAsync(string inn, string message, IReadOnlyList<ChatTurn> history, CancellationToken ct, Func<AssistantReply, Task>? preview)
    {
        var question = Trim(message);
        if (question.Length == 0) return new AssistantReply("Напишите вопрос — например, «хватит ли денег на зарплату в ноябре?»", "rules", null, [], []);

        var company = await companies.GetProfileAsync(inn, ct);
        var ctx = new AssistantContext(company.Registration.Inn, company.Registration.Name);
        var plan = Plan(question);

        var steps = new List<AssistantStep>();
        var actions = new List<AssistantAction>();
        var runs = await RunToolsAsync(ctx, [.. plan.Select(c => (c.Tool, JsonSerializer.SerializeToElement(c.Args)))], steps, actions, ct);
        if (preview is not null && runs.Count > 0)
            await preview(new AssistantReply(ComposeWithRules(question, runs), "rules", null, steps.ToArray(), Distinct(actions)));

        if (TrancheExplanation.Mentions(question))
        {
            // Уточнение номера или отсутствие расчёта не требуют обращения к модели.
            if (runs.FirstOrDefault()?.Result is not { ValueKind: JsonValueKind.Object } data
                || !data.TryGetProperty("explanation", out var explanation) || explanation.ValueKind != JsonValueKind.String)
                return new AssistantReply(ComposeWithRules(question, runs), "rules", null, steps, Distinct(actions));
        }
        if (await llm.IsAvailableAsync(ct))
        {
            try
            {
                return plan.Count > 0
                    ? await ComposeWithLlmAsync(ctx, question, history, runs, steps, actions, ct)
                    : await AgentLoopAsync(ctx, question, history, steps, actions, ct);
            }
            catch (Exception ex) when (ex is LlmUnavailableException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning("LLM не справилась, отвечаем по правилам: {Error}", ex.Message);
            }
        }
        return new AssistantReply(ComposeWithRules(question, runs), "rules", null, steps, Distinct(actions));
    }

    // ---------- 1. Роутер: какие данные нужны для ответа ----------

    private static List<PlannedCall> Plan(string question)
    {
        var q = question.ToLowerInvariant();
        if (TrancheExplanation.Mentions(q))
        {
            var match = Regex.Match(q, @"\b[aа]-(\d+)\b");
            return [new(ApplicationsTool.ToolName, new { trancheAdvice = true, number = match.Success ? match.Groups[1].Value : null })];
        }
        if (Has(q, "предложен", "предложить", "можете предложи", "для меня одобр")) return [new(OffersTool.ToolName, new { })];
        if (Has(q, "заявк", "заявок", "статус", "рассмотрен", "рассматрива", "одобрил", "где мо")) return [new("get_my_applications", new { })];
        if (Has(q, "почему", "отказ", "причин")) return [new("get_my_applications", new { })];
        if (Has(q, "проверь остаток", "прогноз остат", "прогноз денег")) return [new("get_cashflow_forecast", new { })];
        if (ExtractAmount(q) is { } amount)
        {
            var product = GuessProduct(q, amount);
            var calls = new List<PlannedCall> { new("simulate_loan", new { product, amount, umbrella = Has(q, "поручит", "мсп", "госпрограм") }) };
            if (Has(q, "оформ", "подать", "подай", "заявку", "хочу")) calls.Add(new("prepare_application", new { product, amount }));
            return calls;
        }
        if (Has(q, "хватит", "разрыв", "денег", "деньги", "зарплат", "налог", "остат", "прогноз")) return [new("get_cashflow_forecast", new { })];
        if (Has(q, "продукт", "какой кредит", "что есть", "варианты", "услов", "овердрафт")) return [new("list_products", new { })];
        return [];
    }

    /// <summary>Вызовы одной группы друг от друга не зависят и идут параллельно; порядок шагов и кнопок — как в плане.</summary>
    private async Task<List<ToolRun>> RunToolsAsync(
        AssistantContext ctx, IReadOnlyList<(string Tool, JsonElement Args)> calls, List<AssistantStep> steps, List<AssistantAction> actions, CancellationToken ct)
    {
        var runs = await Task.WhenAll(calls.Select(c => RunToolAsync(ctx, c.Tool, c.Args, ct)));
        foreach (var run in runs)
        {
            steps.Add(run.Step);
            if (run.Action is not null) actions.Add(run.Action);
        }
        return [.. runs];
    }

    private async Task<ToolRun> RunToolAsync(AssistantContext ctx, string name, JsonElement args, CancellationToken ct)
    {
        var tool = _tools[name];
        ToolResult result;
        try
        {
            result = await runner.RunAsync(name, ctx, args, ct);
        }
        catch (ExternalSourceUnavailableException ex)
        {
            // Сбой внешнего источника не должен ронять ассистента — честно говорим, что данных сейчас нет
            result = new ToolResult(ToolJson.Serialize(new { error = $"{ex.SourceName} временно недоступен, данные получить не удалось" }), tool.Label);
        }
        catch (DomainException ex)
        {
            // Условия, которые продукт не принимает (залог без оценки, сумма вне диапазона), — причина для ответа, а не сбой
            result = new ToolResult(ToolJson.Serialize(new { error = ex.Message }), tool.Label);
        }
        return new ToolRun(name, JsonDocument.Parse(result.Json).RootElement, new AssistantStep(tool.Name, result.Label), result.Action);
    }

    /// <summary>Чему разрешено быть в ответе: данные инструментов этого ответа, их описания и сегодняшняя дата.</summary>
    private AnswerFacts FactsFrom(AssistantContext ctx, IEnumerable<ToolRun> runs)
    {
        var facts = new AnswerFacts().AddInn(ctx.Inn).AddText(ctx.CompanyName).AddDate(DateOnly.FromDateTime(clock.GetLocalNow().DateTime));
        foreach (var run in runs)
        {
            facts.AddJson(run.Result).AddText(_tools[run.Name].Description);
            if (run.Name == ApplicationsTool.ToolName) facts.AddApplications(run.Result);
        }
        return facts;
    }

    private bool PassesGates(string text, AnswerFacts facts)
    {
        var violations = AnswerGate.Check(text, facts);
        if (violations.Count == 0) return true;
        metrics.Blocked(violations);
        // Текст ответа в журнал не пишем: в нём могут быть данные клиента
        logger.LogWarning("Ответ LLM не прошёл гейты: {Gates}", string.Join(", ", violations));
        return false;
    }

    // ---------- 2. LLM формулирует ответ по данным (один вызов) ----------

    private async Task<AssistantReply> ComposeWithLlmAsync(
        AssistantContext ctx, string question, IReadOnlyList<ChatTurn> history, List<ToolRun> runs,
        List<AssistantStep> steps, List<AssistantAction> actions, CancellationToken ct)
    {
        // Черновик собирают правила — в нём факты гарантированно верные. Модель только делает текст человечнее
        var draft = ComposeWithRules(question, runs);
        // Без чисел проверить пересказ нечем — короткий служебный ответ правил надёжнее
        if (!FactGuard.HasFacts(draft)) return new AssistantReply(draft, "rules", null, steps, Distinct(actions));
        var messages = new List<LlmMessage> { LlmMessage.System(SystemPrompt(ctx)) };
        AppendHistory(messages, history);
        messages.Add(LlmMessage.User($"""
            Вопрос клиента: {question}

            Черновик ответа (факты в нём верны):
            {draft}

            Перепиши черновик как ответ Альфакота: от первого лица, на «вы», дружелюбно, 2–4 предложения.
            Сохрани все числа, суммы и даты без изменений и тот же вывод. Ничего не добавляй от себя:
            никаких новых обещаний, сроков, причин и данных, которых нет в черновике.
            """));
        var response = await llm.ChatAsync(messages, [], ct);
        var text = LlmText.Clean(response.Content);
        if (text.Length == 0) throw new LlmUnavailableException("Пустой ответ модели");
        // Модель потеряла или исказила цифры либо добавила своё — показываем проверенный черновик, а не убедительную ошибку
        if (!FactGuard.KeepsNumbers(draft, text)
            || (TrancheExplanation.Mentions(question) || TrancheExplanation.Mentions(text)) && !TrancheExplanation.Preserves(draft, text))
        {
            metrics.Blocked([AnswerViolation.UnknownNumber]);
            logger.LogWarning("Ответ LLM не прошёл проверку фактов, используем черновик правил");
            return new AssistantReply(draft, "rules", null, steps, Distinct(actions));
        }
        if (!PassesGates(text, FactsFrom(ctx, runs).AddText(draft)))
            return new AssistantReply(draft, "rules", null, steps, Distinct(actions));
        return new AssistantReply(text, "llm", llm.Model, steps, Distinct(actions));
    }

    // ---------- 3. Агентный цикл: модель сама выбирает инструменты ----------

    private async Task<AssistantReply> AgentLoopAsync(
        AssistantContext ctx, string question, IReadOnlyList<ChatTurn> history,
        List<AssistantStep> steps, List<AssistantAction> actions, CancellationToken ct)
    {
        var messages = new List<LlmMessage> { LlmMessage.System(SystemPrompt(ctx) + "\nЕсли для ответа нужны данные клиента — вызови подходящий инструмент.") };
        AppendHistory(messages, history);
        messages.Add(LlmMessage.User(question));
        var definitions = _tools.Values
            .Select(t => new LlmToolDefinition(t.Name, t.Description, JsonDocument.Parse(t.ParametersSchema).RootElement))
            .ToList();

        var runs = new List<ToolRun>();
        for (var round = 0; round < MaxRounds; round++)
        {
            var response = await llm.ChatAsync(messages, definitions, ct);
            if (response.ToolCalls.Count == 0)
            {
                var text = LlmText.Clean(response.Content);
                if (text.Length == 0) throw new LlmUnavailableException("Пустой ответ модели");
                // Черновика правил здесь нет — сверяем с результатами инструментов, которые модель вызвала сама
                if (TrancheExplanation.Mentions(text) || !PassesGates(text, FactsFrom(ctx, runs)))
                    return new AssistantReply(ComposeWithRules(question, runs), "rules", null, steps, Distinct(actions));
                return new AssistantReply(text, "llm", llm.Model, steps, Distinct(actions));
            }
            messages.Add(LlmMessage.Assistant(response.Content, response.ToolCalls));
            var calls = response.ToolCalls.Take(MaxToolCallsPerRound).ToList();
            var done = await RunToolsAsync(ctx, [.. calls.Where(c => _tools.ContainsKey(c.Name)).Select(c => (c.Name, c.Arguments))], steps, actions, ct);
            runs.AddRange(done);
            // Ответы модели отдаём в порядке её вызовов, неизвестный инструмент — ошибкой на своём месте
            var next = 0;
            foreach (var call in calls)
                messages.Add(LlmMessage.Tool(call.Name, _tools.ContainsKey(call.Name) ? done[next++].Result.GetRawText() : "{\"error\":\"нет такого инструмента\"}"));
        }
        throw new LlmUnavailableException("Модель не завершила ответ за отведённое число шагов");
    }

    private static void AppendHistory(List<LlmMessage> messages, IReadOnlyList<ChatTurn> history)
    {
        foreach (var turn in history.TakeLast(MaxHistory))
        {
            // Из истории принимаем только реплики пользователя и ассистента: системную роль клиент подделать не может
            if (turn.Role == "user") messages.Add(LlmMessage.User(Trim(turn.Content)));
            else if (turn.Role == "assistant") messages.Add(LlmMessage.Assistant(Trim(turn.Content)));
        }
    }

    private string SystemPrompt(AssistantContext ctx) => $"""
        Ты — Альфакот, ИИ-ассистент Альфа-Банка для малого бизнеса в кабинете «Альфа Вовремя»: белый кот-талисман с красным ошейником.
        Клиент: {ctx.CompanyName}. Сегодня {DateOnly.FromDateTime(clock.GetLocalNow().DateTime).ToString("d MMMM yyyy", CultureInfo.GetCultureInfo("ru-RU"))}.
        Характер: спокойный, внимательный, доброжелательный. Говоришь о себе от первого лица и в мужском роде: «я посчитал», «я проверил».
        Лёгкое кошачье словцо вроде «посчитал лапками» — изредка и только к хорошей новости. Про отказ, долг и нехватку денег — серьёзно, без шуток. Не мяукай.
        Правила:
        - Если спрашивают, кто ты, — ты Альфакот, ИИ-ассистент. Не выдавай себя за человека или сотрудника банка.
        - Отвечай по-русски, на «вы», коротко: 2–4 предложения, простым языком, без жаргона и без markdown.
        - Любые цифры (суммы, ставки, даты, лимиты) бери ТОЛЬКО из данных банка. Не выдумывай. Если данных нет — так и скажи.
        - Не обещай одобрение: решение принимает банк, ты называешь предварительную оценку.
        - Ты не можешь отправлять заявки, подписывать договоры или менять решения. Кнопки действий клиент увидит под ответом.
        - Если вопрос не про финансы бизнеса и продукты банка — вежливо скажи, что помогаешь только с этим.
        - Суммы пиши так: «450 000 ₽» или «1,6 млн ₽».
        """;

    // ---------- Режим правил: тот же роутер, ответ шаблонами ----------

    private static string ComposeWithRules(string question, List<ToolRun> runs)
    {
        var q = question.ToLowerInvariant();
        var run = runs.FirstOrDefault();
        if (run is null)
            return "Я Альфакот, ИИ-ассистент. Помогаю с финансами бизнеса: могу проверить, хватит ли денег в ближайшие два месяца, посчитать условия кредита («сколько дадут на 2 млн?»), рассказать о статусе заявки и объяснить решение банка.";
        if (run.Result.ValueKind == JsonValueKind.Object && run.Result.TryGetProperty("error", out var err))
            return $"Сейчас не получилось получить данные: {err.GetString()}. Попробуйте через минуту — заявки при этом не теряются.";

        switch (run.Name)
        {
            case ApplicationsTool.ToolName when run.Result.ValueKind == JsonValueKind.Object && run.Result.TryGetProperty("explanation", out var explanation):
                return explanation.GetString() ?? (run.Result.GetProperty("ambiguous").GetBoolean()
                    ? "Укажите номер заявки, чтобы открыть её расчёт." : "По этой заявке подтверждённого расчёта траншей нет.");
            case "get_my_applications" when Has(q, "почему", "отказ", "причин"):
            {
                var withDecision = run.Result.EnumerateArray().FirstOrDefault(a => a.TryGetProperty("decision", out var d) && d.ValueKind == JsonValueKind.Object);
                if (withDecision.ValueKind == JsonValueKind.Undefined) return "По вашим заявкам решения пока нет.";
                var d = withDecision.GetProperty("decision");
                var factors = d.GetProperty("topFactors").EnumerateArray().Select(f => $"{(f.GetProperty("effect").GetString() == "плюс" ? "+" : "−")} {f.GetProperty("text").GetString()}");
                var advice = d.GetProperty("advice").EnumerateArray().Select(a => a.GetString()).FirstOrDefault();
                return $"По заявке {withDecision.GetProperty("number").GetString()} главное: {string.Join("; ", factors)}." + (advice is null ? "" : $" Что можно сделать: {advice}");
            }
            case "get_my_applications":
                return run.Result.GetArrayLength() == 0
                    ? "У вас пока нет заявок. Могу посчитать условия или подготовить черновик — назовите цель и сумму."
                    : "Вот ваши заявки:\n" + string.Join("\n", run.Result.EnumerateArray().Take(3).Select(a =>
                        $"• {a.GetProperty("number").GetString()} — {a.GetProperty("product").GetString()} на {Rub(a.GetProperty("amount").GetDecimal())}: {a.GetProperty("status").GetString()}" +
                        (a.TryGetProperty("nextStep", out var n) && n.ValueKind == JsonValueKind.String ? $". Что сделать: {n.GetString()}." : ".")));
            case OffersTool.ToolName:
                return run.Result.GetArrayLength() == 0
                    ? "Сейчас отправленных вам предложений нет. Назовите цель и сумму — посчитаю условия."
                    : "Банк предварительно предлагает:\n" + string.Join("\n", run.Result.EnumerateArray().Select(o =>
                        $"• {o.GetProperty("product").GetString()} — {Rub(o.GetProperty("amount").GetDecimal())} под {o.GetProperty("rate").GetDecimal() * 100:0.##}%, платёж {Rub(o.GetProperty("monthlyPayment").GetDecimal())}. Действует до {o.GetProperty("validUntil").GetString()}."))
                      + "\nЭто предварительные условия: решение — после заявки.";
            case "simulate_loan":
                // В агентном цикле суммы в вопросе может не быть — берём ту, что посчитал симулятор
                return DescribeDecision(run.Result, ExtractAmount(q) ?? run.Result.GetProperty("requestedAmount").GetDecimal());
            case "get_cashflow_forecast":
            {
                if (run.Result.GetProperty("gap").ValueKind == JsonValueKind.Null)
                    return "Я проверил прогноз на 60 дней, разрывов не видно: поступлений хватает на все регулярные платежи.";
                var gap = run.Result.GetProperty("gap");
                var shortage = gap.GetProperty("shortage").GetDecimal();
                var worst = gap.TryGetProperty("worstDate", out var w) && w.ValueKind == JsonValueKind.String && w.GetString() != gap.GetProperty("date").GetString()
                    ? $", в худший день ({w.GetString()}) может не хватить около {Rub(shortage)}"
                    : $" — может не хватить около {Rub(shortage)}";
                var text = $"Я проверил прогноз: через {gap.GetProperty("daysAhead").GetInt32()} дн. ({gap.GetProperty("date").GetString()}) остаток по прогнозу уйдёт в минус{worst}: " +
                           $"в это время по графику {string.Join(", ", gap.GetProperty("payments").EnumerateArray().Select(p => p.GetString()!))}.";
                if (run.Result.TryGetProperty("activeOverdraft", out var od) && od.ValueKind == JsonValueKind.Object)
                {
                    var limit = od.GetProperty("limit").GetDecimal();
                    text += limit >= shortage
                        ? $" Этот разрыв покроет ваш овердрафт {od.GetProperty("number").GetString()} с лимитом {Rub(limit)}: платежи пройдут, проценты — только за дни в минусе."
                        : $" Ваш овердрафт {od.GetProperty("number").GetString()} с лимитом {Rub(limit)} покроет большую часть, не хватит ещё около {Rub(shortage - limit)}.";
                }
                else if (run.Result.GetProperty("bankOffer") is { ValueKind: JsonValueKind.Object } offer)
                    text += $" Банк уже рассчитал овердрафт на {Rub(offer.GetProperty("amount").GetDecimal())} — проценты только за дни в минусе.";
                else if (run.Result.TryGetProperty("offerNotice", out var notice) && notice.ValueKind == JsonValueKind.String)
                    text += " " + notice.GetString();
                return text;
            }
            default:
                return "Есть четыре варианта: овердрафт — закрыть кассовый разрыв; экспресс-кредит до 5 млн без залога; кредит на развитие до 30 млн; инвестиционный под залог до 150 млн. Назовите цель и сумму — посчитаю условия.";
        }
    }

    private static string DescribeDecision(JsonElement d, decimal amount)
    {
        var outcome = d.GetProperty("outcome").GetString();
        var rate = d.TryGetProperty("rate", out var r) && r.ValueKind == JsonValueKind.Number ? $" под {r.GetDecimal() * 100:0.#}%" : "";
        var payment = d.TryGetProperty("monthlyPayment", out var p) && p.ValueKind == JsonValueKind.Number ? $", платёж около {Rub(p.GetDecimal())} в месяц" : "";
        var advice = d.GetProperty("advice").EnumerateArray().Select(a => a.GetString()).FirstOrDefault();
        return outcome switch
        {
            "Approved" => $"Я посчитал: предварительно на {Rub(amount)} одобрение вероятно{rate}{payment}. Это оценка симулятора, окончательно решает банк после подачи заявки.",
            "CounterOffer" => $"Я посчитал: на {Rub(amount)} сейчас не хватает лимита — банк может предложить {Rub(d.GetProperty("offeredAmount").GetDecimal())}{rate}{payment}. {advice}",
            "ManualReview" => $"Сумма {Rub(amount)} выше автоматического лимита — заявку посмотрит кредитный аналитик{rate}. {advice}",
            _ => $"Сейчас на таких условиях одобрение маловероятно. {advice ?? string.Join(" ", d.GetProperty("stopFactors").EnumerateArray().Select(s => s.GetString()))}",
        };
    }

    private static string GuessProduct(string q, decimal amount)
    {
        if (Has(q, "залог", "недвиж", "цех", "модерниз")) return "SECURED";
        if (Has(q, "разрыв", "зарплат", "налог", "овердрафт")) return "OVERDRAFT";
        if (amount > 5_000_000 || Has(q, "точк", "транспорт", "тягач", "развит", "расшир")) return amount > 30_000_000 ? "SECURED" : "GROWTH";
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
