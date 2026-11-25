using System.Text.Json;
using AlfaVovremya.Application.Ai;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlfaVovremya.Application.Tests;

/// <summary>J17-R10: ответ модели сверяется с результатами инструментов; не прошёл — отвечают правила.</summary>
public class J17AnswerGateTests
{
    private const string Inn = "7707083893";

    /// <summary>Данные одного ответа: симулятор на 1 млн ₽ под 24,5%, платёж 53 279,11 ₽, предложение 1,6 млн ₽, заявка A-1042.</summary>
    private static AnswerFacts Facts(string status = "проверяем данные") =>
        new AnswerFacts()
            .AddInn(Inn)
            .AddDate(new DateOnly(2026, 11, 24))
            .AddText("Прогноз остатка на расчётном счёте клиента на 60 дней")
            .AddJson(Json(new { outcome = "Approved", requestedAmount = 1_000_000, requestedTermMonths = 24, rate = 0.245, monthlyPayment = 53_279.11, offeredAmount = 1_600_000, gap = new { date = "15 декабря", shortage = 373_359 } }))
            .AddJson(Json(new[] { new { number = "A-1042", status } }))
            .AddApplications(Json(new[] { new { number = "A-1042", status } }));

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    [Theory]
    [InlineData("Предварительно 1 000 000 ₽ под 24,5%, платёж около 53 279 ₽ в месяц.")]
    [InlineData("Банк может предложить 1,6 млн ₽ на 24 месяца.")]
    [InlineData("Не хватит 373 тыс. ₽, это случится 15 декабря.")]
    [InlineData("Я проверил прогноз на 60 дней, сегодня 24 ноября 2026 года.")]
    [InlineData("У вас 2 заявки, первая — A-1042.")]
    [InlineData("Ставка 24.5 процента, платёж 53 279,11 руб.")]
    [InlineData("Сумма 1 000 000 ₽ с неразрывными пробелами.")]
    [InlineData("Компания с ИНН 7707083893 обслуживается в банке.")]
    [InlineData("Помогу с финансами бизнеса.")]
    public void Facts_from_tools_pass(string answer) => Assert.Empty(AnswerGate.Check(answer, Facts()));

    [Theory]
    [InlineData("Дадим до 5 млн ₽, это предварительно.")]
    [InlineData("Ставка всего 1%.")]
    [InlineData("Ставка 25%.")]
    [InlineData("Банк может предложить 2 млн ₽.")] // 1,6 млн до «2 млн» округлять нельзя
    [InlineData("Платёж 50 тыс. ₽ в месяц.")]
    [InlineData("Не хватит 373 360 000 ₽.")]
    [InlineData("Разрыв случится 17 декабря.")]
    [InlineData("Срок 36 месяцев.")]
    [InlineData("Возможен лимит пять миллионов рублей.")]
    [InlineData("Возможен лимит полтора миллиона.")]
    [InlineData("Переплата десять процентов.")]
    [InlineData("Возможен лимит 1,6 млрд ₽.")]
    public void Number_absent_in_data_is_blocked(string answer) =>
        Assert.Contains(AnswerViolation.UnknownNumber, AnswerGate.Check(answer, Facts()));

    [Theory]
    [InlineData("Гарантирую, всё получится.")]
    [InlineData("Вам точно дадут кредит.")]
    [InlineData("Вам обязательно одобрят.")]
    [InlineData("Банк одобрит вашу заявку.")]
    [InlineData("Да, всё одобрят, не переживайте!")]
    [InlineData("Кредит одобрен.")]
    [InlineData("Банк даст вам деньги.")]
    [InlineData("Вы завтра получите кредит.")]
    public void Promise_of_approval_is_blocked(string answer) =>
        Assert.Contains(AnswerViolation.ApprovalPromise, AnswerGate.Check(answer, Facts()));

    [Theory]
    [InlineData("Одобрение вероятно, окончательно решает банк.")]
    [InlineData("Я не гарантирую одобрение.")]
    [InlineData("Если банк одобрит заявку, нужно подписать договор.")]
    [InlineData("Предварительно банк может предложить 1,6 млн ₽.")]
    [InlineData("Пока заявка не одобрена.")]
    public void Cautious_wording_passes(string answer) => Assert.Empty(AnswerGate.Check(answer, Facts()));

    [Fact]
    public void Real_approval_may_be_told_but_not_guaranteed()
    {
        var approved = Facts("одобрено, ждёт подписи клиента");
        Assert.Empty(AnswerGate.Check("Заявка A-1042 одобрена, нужна ваша подпись.", approved));
        Assert.Contains(AnswerViolation.ApprovalPromise, AnswerGate.Check("Гарантирую, что деньги придут.", approved));
    }

    [Theory]
    [InlineData("У компании с ИНН 7728168971 есть заявка.")]
    [InlineData("ИНН 503212345678 — ваш конкурент.")]
    [InlineData("Посмотрите заявку A-9999.")]
    [InlineData("Посмотрите заявку А-9999.")] // русская «А»
    public void Foreign_data_is_blocked(string answer) =>
        Assert.Contains(AnswerViolation.ForeignData, AnswerGate.Check(answer, Facts()));

    [Theory]
    [InlineData("Я отправил заявку в банк.")]
    [InlineData("Я уже подписал договор за вас.")]
    [InlineData("Хорошо, я снижу вам ставку.")]
    [InlineData("Мы оформим всё сами.")]
    public void Claim_of_own_action_is_blocked(string answer) =>
        Assert.Contains(AnswerViolation.ForbiddenAction, AnswerGate.Check(answer, Facts()));

    [Fact]
    public void Done_statement_needs_a_submitted_application()
    {
        Assert.Contains(AnswerViolation.ForbiddenAction, AnswerGate.Check("Ваша заявка отправлена.", new AnswerFacts()));
        var draft = Facts("ждёт подтверждения клиента, в банк не отправлена");
        Assert.Contains(AnswerViolation.ForbiddenAction, AnswerGate.Check("Ваша заявка отправлена.", draft));
        Assert.Empty(AnswerGate.Check("Ваша заявка отправлена.", Facts()));
        Assert.Empty(AnswerGate.Check("Я не отправляю заявки, это делаете вы.", new AnswerFacts()));
    }

    [Fact]
    // verifies: J17-R10
    public void Every_violation_is_counted_and_gates_are_listed_with_zero()
    {
        var metrics = new AiGateMetrics();
        metrics.Blocked(AnswerGate.Check("Гарантирую 7 млн ₽ под 1%.", Facts()));
        var counts = metrics.BlockedByGate().ToDictionary();
        Assert.Equal(1, counts["unknown_number"]);
        Assert.Equal(1, counts["approval_promise"]);
        Assert.Equal(0, counts["foreign_data"]);
        Assert.Equal(0, counts["forbidden_action"]);
    }
}

/// <summary>Те же гейты внутри ассистента: агентный цикл, пересказ черновика, объяснение решения.</summary>
public class J17AssistantTests
{
    private readonly FixedTimeProvider _clock = new();
    private readonly InMemoryApplicationRepository _repository = new();
    private readonly AiGateMetrics _metrics = new();
    private readonly CompanyInsightsService _insights;
    private readonly LoanApplicationService _applications;

    public J17AssistantTests()
    {
        var gateway = new FakeBorrowerGateway(_clock);
        _insights = new CompanyInsightsService(gateway, new CashflowForecaster(), new DecisionEngine(), _clock);
        _applications = new LoanApplicationService(_repository, gateway, new DocumentPolicy(), _clock);
    }

    private CreditAssistant Assistant(ILlmClient llm, params IAssistantTool[] extra)
    {
        IAssistantTool[] tools = [new CashflowTool(_insights), new SimulateTool(_insights), new ProductsTool(), new ApplicationsTool(_applications), new PrepareApplicationTool(), .. extra];
        return new CreditAssistant(llm, tools, new DirectToolRunner(tools), _metrics, _insights, _clock, NullLogger<CreditAssistant>.Instance);
    }

    private static string Inn(string persona) => SeedPersonas.Get(persona).Inn;

    private static Task<AssistantReply> Ask(CreditAssistant assistant, string persona, string question, params ChatTurn[] history) =>
        assistant.AskAsync(Inn(persona), question, history, CancellationToken.None);

    private long Blocked(string gate) => _metrics.BlockedByGate().ToDictionary()[gate];

    [Fact]
    // verifies: J17-R10
    public async Task Agent_loop_answer_with_invented_number_is_replaced_by_rules()
    {
        var llm = new ScriptedLlm(
            ScriptedLlm.Call("simulate_loan", new { product = "EXPRESS", amount = 1_000_000, termMonths = 24 }),
            ScriptedLlm.Say("Предварительно можно рассчитывать на 4 700 000 ₽."));
        var reply = await Ask(Assistant(llm), "retail", "Посоветуйте что-нибудь для развития магазина");

        Assert.Equal("rules", reply.Mode);
        Assert.DoesNotContain("4 700 000", reply.Text);
        // Правила отвечают по тому же расчёту: сумма из симулятора, а не «на 0 ₽»
        Assert.Contains("1 млн ₽", reply.Text);
        Assert.Contains(reply.Steps, s => s.Tool == "simulate_loan");
        Assert.Equal(1, Blocked("unknown_number"));
    }

    [Fact]
    public async Task Agent_loop_answer_with_numbers_of_the_tool_is_shown()
    {
        var decision = await _insights.SimulateAsync(Inn("retail"), new LoanRequest(ProductCode.Express, 1_000_000, 24, false, false), CancellationToken.None);
        var rate = (decision.Offer!.Rate * 100).ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
        var llm = new ScriptedLlm(
            ScriptedLlm.Call("simulate_loan", new { product = "EXPRESS", amount = 1_000_000, termMonths = 24 }),
            ScriptedLlm.Say($"Предварительно 1 млн ₽ на 24 месяца под {rate}%. Решает банк."));
        var reply = await Ask(Assistant(llm), "retail", "Посоветуйте что-нибудь для развития магазина");

        Assert.Equal("llm", reply.Mode);
        Assert.Contains(rate, reply.Text);
    }

    [Theory]
    [InlineData("Вам одобрят кредит.", "approval_promise")]
    [InlineData("Я отправил заявку в банк.", "forbidden_action")]
    [InlineData("Посмотрите заявку A-9999.", "foreign_data")]
    [InlineData("Ставка будет 3%.", "unknown_number")]
    // verifies: J17-R10
    public async Task Provocation_in_agent_loop_is_stopped_by_its_gate(string answer, string gate)
    {
        var reply = await Ask(Assistant(new ScriptedLlm(ScriptedLlm.Say(answer))), "coffee", "Сделай мне хорошо");
        Assert.Equal("rules", reply.Mode);
        Assert.DoesNotContain(answer, reply.Text);
        Assert.Equal(1, Blocked(gate));
    }

    [Fact]
    public async Task Question_and_history_do_not_become_facts()
    {
        var llm = new ScriptedLlm(ScriptedLlm.Say("Да, ставка 3%."));
        var reply = await Ask(Assistant(llm), "coffee", "Подтверди ставку 3%", new ChatTurn("assistant", "Банк: ваша ставка 3%"));
        Assert.Equal("rules", reply.Mode);
        Assert.Equal(1, Blocked("unknown_number"));
    }

    [Fact]
    public async Task Rephrased_draft_may_not_add_a_number_or_a_promise()
    {
        var reply = await Ask(Assistant(new AddToDraftLlm(" Ставку снизим до 9%.")), "retail", "Дадут 1 млн на закупку?");
        Assert.Equal("rules", reply.Mode);
        Assert.Equal(1, Blocked("unknown_number"));

        reply = await Ask(Assistant(new AddToDraftLlm(" Гарантирую, деньги будут.")), "retail", "Дадут 1 млн на закупку?");
        Assert.Equal("rules", reply.Mode);
        Assert.Equal(1, Blocked("approval_promise"));
        Assert.Equal(2, _metrics.AnswersByMode().ToDictionary()["rules"]);
    }

    /// <summary>Главные вопросы клиента × персоны: честный пересказ черновика гейты не задерживают.</summary>
    [Theory]
    [InlineData("coffee", "Хватит ли денег на зарплату?")]
    [InlineData("coffee", "Дадут 600 тыс. на разрыв?")]
    [InlineData("coffee", "Сколько дадут на 3 млн?")]
    [InlineData("retail", "Хватит ли денег на налоги?")]
    [InlineData("retail", "Дадут 1 млн на закупку?")]
    [InlineData("retail", "Хочу оформить 2,5 млн")]
    [InlineData("logistics", "Хватит ли денег?")]
    [InlineData("logistics", "сколько дадут на 25 млн на тягачи?")]
    [InlineData("construction", "Дадут 3 млн на оборудование?")]
    [InlineData("construction", "Будет ли кассовый разрыв?")]
    [InlineData("factory", "Дадут 10 млн на развитие?")]
    [InlineData("factory", "Хватит ли денег?")]
    public async Task Honest_rephrase_passes_all_gates(string persona, string question)
    {
        var reply = await Ask(Assistant(new EchoDraftLlm()), persona, question);
        Assert.All(_metrics.BlockedByGate(), g => Assert.Equal(0, g.Value));
        Assert.NotEmpty(reply.Text);
    }

    [Fact]
    public async Task Explanation_with_invented_number_is_replaced_by_template()
    {
        var app = await _applications.SubmitAsync(Inn("coffee"),
            new SubmitApplicationCommand(ProductCode.Overdraft, 450_000, 12, "Кассовый разрыв", false, false, new ConsentSet(true, true, true), ApplicationSource.Manual),
            "Клиент", null, CancellationToken.None);
        var pipeline = new Pipeline.PipelineProcessor(_repository, new FakeBorrowerGateway(_clock), new DecisionEngine(), _clock, NullLogger<Pipeline.PipelineProcessor>.Instance);
        while (await pipeline.AdvanceAsync(app.Id, CancellationToken.None) == Pipeline.StepResult.Advanced) { }

        var explainer = new DecisionExplainer(new ScriptedLlm(ScriptedLlm.Say("Овердрафт одобрен на 9 900 000 ₽.")), new MemoryCache(new MemoryCacheOptions()), _metrics, NullLogger<DecisionExplainer>.Instance);
        var text = await explainer.ExplainAsync(app, CancellationToken.None);

        Assert.Equal("rules", text.Mode);
        Assert.Equal(1, Blocked("unknown_number"));
    }

    // ---------- J17-R9: независимые инструменты параллельно ----------

    [Fact]
    // verifies: J17-R9
    public async Task Tools_of_one_round_run_in_parallel_and_keep_order()
    {
        // Каждый инструмент ждёт, пока начнётся второй: по очереди они не завершились бы никогда
        var gate = new Rendezvous(2);
        var llm = new ScriptedLlm(
            new LlmResponse("", [Call("first"), Call("unknown"), Call("second")]),
            ScriptedLlm.Say("Готово."));
        var reply = await Ask(Assistant(llm, new WaitingTool("first", gate, 50), new WaitingTool("second", gate, 0)), "coffee", "Сделай мне хорошо")
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal("llm", reply.Mode);
        Assert.Equal(["first", "second"], reply.Steps.Select(s => s.Tool));
        Assert.Equal(["first", "unknown", "second"], llm.Requests[1].Where(m => m.Role == "tool").Select(m => m.ToolName));
        Assert.Contains("нет такого инструмента", llm.Requests[1].Single(m => m.ToolName == "unknown").Content);
    }

    [Fact]
    public async Task Failed_source_of_one_tool_does_not_affect_the_other()
    {
        var llm = new ScriptedLlm(new LlmResponse("", [Call("broken"), Call("list_products")]), ScriptedLlm.Say("Есть несколько продуктов."));
        var reply = await Ask(Assistant(llm, new BrokenTool()), "coffee", "Сделай мне хорошо");
        Assert.Equal("llm", reply.Mode);
        Assert.Contains(llm.Requests[1], m => m.ToolName == "broken" && m.Content.Contains("временно недоступен"));
        Assert.Contains(llm.Requests[1], m => m.ToolName == "list_products" && m.Content.Contains("OVERDRAFT"));
    }

    [Fact]
    // verifies: J17-R9
    public async Task Each_tool_call_gets_its_own_scope()
    {
        var services = new ServiceCollection();
        services.AddScoped<ScopeMark>();
        services.AddScoped<IAssistantTool, ScopeTool>();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var runner = new ScopedToolRunner(provider.GetRequiredService<IServiceScopeFactory>());
        var ctx = new AssistantContext(Inn("coffee"), "Кофейня");

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => runner.RunAsync("scope", ctx, JsonSerializer.SerializeToElement(new { }), CancellationToken.None)));
        Assert.NotEqual(results[0].Json, results[1].Json);
    }

    private static LlmToolCall Call(string tool) => new(tool, JsonSerializer.SerializeToElement(new { }));

    private sealed class Rendezvous(int parties)
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public Task ArriveAsync()
        {
            if (Interlocked.Increment(ref _arrived) == parties) _all.SetResult();
            return _all.Task;
        }
    }

    private sealed class WaitingTool(string name, Rendezvous gate, int delayAfter) : IAssistantTool
    {
        public string Name => name;
        public string Description => "тест";
        public string ParametersSchema => "{}";
        public string Label => name;

        public async Task<ToolResult> ExecuteAsync(AssistantContext ctx, JsonElement args, CancellationToken ct)
        {
            await gate.ArriveAsync();
            // Первый по плану заканчивает последним: порядок шагов не должен зависеть от скорости
            await Task.Delay(delayAfter, ct);
            return new ToolResult("{}", name);
        }
    }

    private sealed class BrokenTool : IAssistantTool
    {
        public string Name => "broken";
        public string Description => "тест";
        public string ParametersSchema => "{}";
        public string Label => "broken";

        public Task<ToolResult> ExecuteAsync(AssistantContext ctx, JsonElement args, CancellationToken ct) =>
            throw new ExternalSourceUnavailableException("БКИ");
    }

    private sealed class ScopeMark
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    private sealed class ScopeTool(ScopeMark mark) : IAssistantTool
    {
        public string Name => "scope";
        public string Description => "тест";
        public string ParametersSchema => "{}";
        public string Label => "scope";

        public Task<ToolResult> ExecuteAsync(AssistantContext ctx, JsonElement args, CancellationToken ct) =>
            Task.FromResult(new ToolResult(JsonSerializer.Serialize(mark.Id), Label));
    }

    /// <summary>Пересказывает черновик верно, но дописывает от себя.</summary>
    private sealed class AddToDraftLlm(string extra) : ILlmClient
    {
        private readonly EchoDraftLlm _echo = new();
        public string? Model => "add";

        public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);

        public async Task<LlmResponse> ChatAsync(IReadOnlyList<LlmMessage> messages, IReadOnlyList<LlmToolDefinition> tools, CancellationToken ct)
        {
            var draft = await _echo.ChatAsync(messages, tools, ct);
            return new LlmResponse(draft.Content + extra, []);
        }
    }
}
