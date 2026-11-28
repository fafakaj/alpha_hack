using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Ai;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.DraftChecks;
using AlfaVovremya.Application.Metrics;
using AlfaVovremya.Application.Notifications;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using DraftCheckStatus = AlfaVovremya.Domain.DraftChecks.DraftCheckStatus;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlfaVovremya.Application.Tests;

/// <summary>Агентский канал: доступы, черновики, подтверждение клиентом. Черновик не влияет ни на клиента, ни на банк.</summary>
public class AgentChannelTests
{
    private sealed class PassingChecks : IDraftCheckStore
    {
        public Task<DraftCheckList> ReadAsync(LoanApplication a, CancellationToken ct) => Task.FromResult(
            new DraftCheckList(a.DraftRevision, DraftGates.Types.Keys.Select(code => new DraftCheck {
                ApplicationId = a.Id, Revision = a.DraftRevision, Gate = code, Status = CheckStatus.Passed }).ToList()));
        public Task<DraftCheckList> PrepareSendAsync(LoanApplication a, CancellationToken ct) => ReadAsync(a, ct);
        public Task<DraftCheckList> RetryAsync(LoanApplication a, CancellationToken ct) => ReadAsync(a, ct);
    }
    private static readonly AgentRef Agent = StubAgentDirectory.Sokolova;
    private static readonly AgentRef Rival = StubAgentDirectory.Demin;
    private static readonly ConsentSet Consents = new(true, true, true);
    private static readonly DraftTerms Express = new(ProductCode.Express, 800_000, 24, "Оборудование", false, false);
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly FixedTimeProvider _clock = new();
    private readonly InMemoryApplicationRepository _repository = new();
    private readonly InMemoryAgentRepository _agents = new();
    private readonly FakeBorrowerGateway _gateway;
    private readonly LoanApplicationService _loans;
    private readonly AgentMandateService _mandates;
    private readonly AgentDraftService _drafts;

    public AgentChannelTests()
    {
        _gateway = new FakeBorrowerGateway(_clock);
        _loans = new LoanApplicationService(_repository, _gateway, new DocumentPolicy(), _clock);
        _mandates = new AgentMandateService(_agents, _repository, _gateway, _clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentMandateService>.Instance);
        _drafts = new AgentDraftService(_repository, _mandates, _loans, _agents, _clock, new PassingChecks());
    }

    private static string Inn(string persona) => SeedPersonas.Get(persona).Inn;

    private async Task<AgentMandate> GrantAsync(AgentRef agent, string persona, MandateRights rights = MandateRights.All)
    {
        var mandate = await _mandates.RequestAsync(agent, Inn(persona), rights, 90, Ct);
        return await _mandates.ConfirmAsync(Inn(persona), mandate.Id, "Клиент", Ct);
    }

    private async Task<LoanApplication> SentAsync(string persona, DraftTerms terms)
    {
        var draft = await _drafts.CreateAsync(Agent, Inn(persona), terms, null, Ct);
        return await _drafts.SendAsync(Agent, Inn(persona), draft.Id, Ct);
    }

    private Task<LoanApplication> SubmitAsync(string persona, ProductCode product, decimal amount, int term) =>
        _loans.SubmitAsync(Inn(persona), new SubmitApplicationCommand(product, amount, term, "Сам", false, false, Consents, ApplicationSource.Manual), "Клиент", null, Ct);

    // ---------- Доступ ----------

    [Fact]
    // verifies: J8-R4
    public async Task Agent_without_pending_revoked_or_expired_access_sees_not_found()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct)); // без доступа
        var pending = await _mandates.RequestAsync(Agent, Inn("coffee"), MandateRights.All, 90, Ct);
        await Assert.ThrowsAsync<NotFoundException>(() => _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct)); // ожидает

        await _mandates.ConfirmAsync(Inn("coffee"), pending.Id, "Клиент", Ct);
        var draft = await _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct);

        _clock.Now += TimeSpan.FromDays(90); // истёк
        await Assert.ThrowsAsync<NotFoundException>(() => _drafts.GetAsync(Agent, Inn("coffee"), draft.Id, Ct));
        Assert.Empty(await _drafts.ListAsync(Agent, Ct));
    }

    [Fact]
    public async Task Revocation_works_from_next_call_and_closes_unsent_applications_of_this_agent_only()
    {
        var mandate = await GrantAsync(Agent, "coffee");
        await GrantAsync(Rival, "coffee");
        var draft = await _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct);
        var sent = await SentAsync("coffee", new DraftTerms(ProductCode.Growth, 1_500_000, 36, "Ремонт", false, false));
        var rivals = await _drafts.CreateAsync(Rival, Inn("coffee"), Express, null, Ct);

        await _mandates.RevokeAsync(Inn("coffee"), mandate.Id, "Клиент", Ct);

        await Assert.ThrowsAsync<NotFoundException>(() => _drafts.SendAsync(Agent, Inn("coffee"), draft.Id, Ct));
        Assert.Equal((ApplicationStatus.Cancelled, ApplicationStatus.Cancelled), (draft.Status, sent.Status));
        Assert.Equal(ApplicationStatus.Draft, rivals.Status);
    }

    [Fact]
    public async Task Revocation_does_not_touch_application_already_in_bank()
    {
        var mandate = await GrantAsync(Agent, "coffee");
        var sent = await SentAsync("coffee", Express);
        await _loans.ConfirmDraftAsync(Inn("coffee"), sent.Id, Consents, 1, "Клиент", Ct);
        await _mandates.RevokeAsync(Inn("coffee"), mandate.Id, "Клиент", Ct);
        Assert.Equal(ApplicationStatus.Submitted, sent.Status);
        await Assert.ThrowsAsync<NotFoundException>(() => _drafts.GetAsync(Agent, Inn("coffee"), sent.Id, Ct));
    }

    [Fact]
    // verifies: J8-R4
    public async Task Agent_does_not_see_other_agents_and_clients_own_applications()
    {
        await GrantAsync(Agent, "coffee");
        await GrantAsync(Rival, "coffee");
        var mine = await _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct);
        var own = await SubmitAsync("coffee", ProductCode.Express, 500_000, 12);

        await Assert.ThrowsAsync<NotFoundException>(() => _drafts.GetAsync(Rival, Inn("coffee"), mine.Id, Ct));
        await Assert.ThrowsAsync<NotFoundException>(() => _drafts.UpdateAsync(Rival, Inn("coffee"), mine.Id, Express, mine.DraftRevision, Ct));
        await Assert.ThrowsAsync<NotFoundException>(() => _drafts.GetAsync(Agent, Inn("coffee"), own.Id, Ct));
        Assert.Empty(await _drafts.ListAsync(Rival, Ct));
    }

    [Fact]
    // verifies: J8-R4
    public async Task Agent_cannot_reach_application_through_another_client()
    {
        await GrantAsync(Agent, "coffee");
        await GrantAsync(Agent, "logistics");
        var draft = await _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct);
        await Assert.ThrowsAsync<NotFoundException>(() => _drafts.GetAsync(Agent, Inn("logistics"), draft.Id, Ct));
    }

    [Fact]
    public async Task Rights_limit_what_agent_can_do()
    {
        await GrantAsync(Agent, "coffee", MandateRights.ViewApplications);
        await Assert.ThrowsAsync<NotFoundException>(() => _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct));
        Assert.Empty(await _drafts.ListAsync(Agent, Ct));
    }

    [Fact]
    public async Task Renewal_keeps_limited_rights_and_client_can_restore_preparation_on_the_same_draft()
    {
        var inn = Inn("logistics");
        var mandate = await GrantAsync(Agent, "logistics");
        var draft = await _drafts.CreateAsync(Agent, inn, Express, null, Ct);
        var gate = new MandateValidGate(_agents, _clock);
        await _mandates.ChangeTermsAsync(inn, mandate.Id, MandateRights.ViewApplications | MandateRights.UploadDocuments, null, "Клиент", Ct);
        await _mandates.RequestRenewalAsync(Agent, mandate.Id, 90, Ct);
        await _mandates.DecideRenewalAsync(inn, mandate.Id, mandate.PendingRenewal!.Id, true, "Клиент", Ct);

        var renewed = mandate.DomainEvents.OfType<MandateChanged>().Single(e => e.Change == MandateChange.RenewalConfirmed);
        var note = Assert.Single(NotificationRules.For(mandate, renewed));
        Assert.Contains("просматривать заявки, загружать документы", note.Text);
        Assert.DoesNotContain("готовить заявки", note.Text);
        var result = await gate.CheckAsync(draft, Ct);
        Assert.Equal(DraftCheckStatus.Blocked, result.Status);
        Assert.Contains("не разрешил готовить заявки", result.Message);
        Assert.Equal(draft.Id, (await _drafts.GetAsync(Agent, inn, draft.Id, Ct)).Id);
        await Assert.ThrowsAsync<NotFoundException>(() => _drafts.UpdateAsync(Agent, inn, draft.Id, Express, draft.DraftRevision, Ct));

        await _mandates.ChangeTermsAsync(inn, mandate.Id, MandateRights.All, null, "Клиент", Ct);
        Assert.Equal(DraftCheckStatus.Passed, (await gate.CheckAsync(draft, Ct)).Status);
        var updated = await _drafts.UpdateAsync(Agent, inn, draft.Id, Express with { Amount = 900_000 }, draft.DraftRevision, Ct);
        Assert.Equal(900_000m, updated.Amount);
        Assert.Equal(ApplicationStatus.AwaitingClient, (await _drafts.SendAsync(Agent, inn, draft.Id, Ct)).Status);
    }

    [Fact]
    public async Task Access_is_only_to_bank_clients_and_repeated_request_returns_the_same()
    {
        // ИП из розницы обслуживается в другом банке, второго ИНН нет в реестре — ответ одинаковый (P2)
        var notClient = await Assert.ThrowsAsync<NotFoundException>(() => _mandates.RequestAsync(Agent, Inn("retail"), MandateRights.All, 90, Ct));
        var notRegistered = await Assert.ThrowsAsync<NotFoundException>(() => _mandates.RequestAsync(Agent, "7707083893", MandateRights.All, 90, Ct));
        Assert.Equal(AgentMandateService.RequestRefused, notClient.Message);
        Assert.Equal(notClient.Message, notRegistered.Message);
        await Assert.ThrowsAsync<DomainException>(() => _mandates.RequestAsync(Agent, "123", MandateRights.All, 90, Ct));

        var first = await _mandates.RequestAsync(Agent, Inn("coffee"), MandateRights.All, 90, Ct);
        Assert.Equal(first.Id, (await _mandates.RequestAsync(Agent, Inn("coffee"), MandateRights.All, 90, Ct)).Id);

        _clock.Now += TimeSpan.FromDays(AgentMandate.RequestLifetimeDays);
        Assert.NotEqual(first.Id, (await _mandates.RequestAsync(Agent, Inn("coffee"), MandateRights.All, 90, Ct)).Id);
        Assert.Equal(MandateStatus.Expired, first.Status);
    }

    [Fact]
    public async Task Client_cannot_answer_for_another_company()
    {
        var mandate = await _mandates.RequestAsync(Agent, Inn("coffee"), MandateRights.All, 90, Ct);
        await Assert.ThrowsAsync<NotFoundException>(() => _mandates.ConfirmAsync(Inn("logistics"), mandate.Id, "Клиент", Ct));
        await Assert.ThrowsAsync<NotFoundException>(() => _mandates.RevokeAsync(Inn("logistics"), mandate.Id, "Клиент", Ct));
    }

    // ---------- Черновик не влияет на клиента и банк ----------

    [Fact]
    public async Task Draft_does_not_take_limit_or_product()
    {
        await GrantAsync(Agent, "logistics");
        await SentAsync("logistics", new DraftTerms(ProductCode.Express, 5_000_000, 36, "Тягачи", false, false));
        await _drafts.CreateAsync(Agent, Inn("logistics"), new DraftTerms(ProductCode.Growth, 10_000_000, 36, "Склад", false, false), null, Ct);

        Assert.Empty(await OwnExposures.LoadAsync(_repository, Inn("logistics"), null, _clock.GetUtcNow(), Ct));
        var insights = new CompanyInsightsService(_gateway, new CashflowForecaster(), new DecisionEngine(), _clock, _repository);
        var clean = new CompanyInsightsService(_gateway, new CashflowForecaster(), new DecisionEngine(), _clock, new InMemoryApplicationRepository());
        var request = new LoanRequest(ProductCode.Growth, 6_000_000, 36, false, false, null);
        Assert.Equal((await clean.SimulateAsync(Inn("logistics"), request, Ct)).Limit, (await insights.SimulateAsync(Inn("logistics"), request, Ct)).Limit);
        // Свою заявку на тот же продукт клиент подаёт свободно
        Assert.Equal(ApplicationStatus.Submitted, (await SubmitAsync("logistics", ProductCode.Express, 1_000_000, 24)).Status);
    }

    [Fact]
    public async Task Bank_never_sees_unconfirmed_applications()
    {
        await GrantAsync(Agent, "coffee");
        var draft = await _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct);
        var sent = await SentAsync("coffee", new DraftTerms(ProductCode.Growth, 1_500_000, 36, "Ремонт", false, false));
        var declined = await SentAsync("coffee", Express);
        await _loans.CancelAsync(declined.Id, "Клиент", Ct);

        Assert.Empty(await _loans.ListForBackofficeAsync(null, Ct));
        foreach (var id in new[] { draft.Id, sent.Id, declined.Id })
        {
            await Assert.ThrowsAsync<NotFoundException>(() => _loans.GetAsync(id, Ct));
            await Assert.ThrowsAsync<NotFoundException>(() => _loans.DecideAsync(id, UnderwriterVerdict.Reject, "Андеррайтер", "нет", Ct));
            await Assert.ThrowsAsync<NotFoundException>(() => _loans.RetryPipelineAsync(id, "Андеррайтер", Ct));
        }
    }

    [Fact]
    public async Task Client_sees_application_only_after_agent_sent_it()
    {
        await GrantAsync(Agent, "coffee");
        var draft = await _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct);
        Assert.Empty(await _loans.ListByCompanyAsync(Inn("coffee"), Ct));
        await Assert.ThrowsAsync<NotFoundException>(() => _loans.GetOwnedAsync(Inn("coffee"), draft.Id, Ct));

        await _drafts.SendAsync(Agent, Inn("coffee"), draft.Id, Ct);
        Assert.Single(await _loans.ListByCompanyAsync(Inn("coffee"), Ct));
        await _loans.ReturnDraftAsync(Inn("coffee"), draft.Id, "Другой срок", 1, "Клиент", Ct);
        Assert.Single(await _loans.ListByCompanyAsync(Inn("coffee"), Ct)); // возвращённую клиент по-прежнему видит
    }

    // ---------- Подтверждение ----------

    [Fact]
    public async Task Confirmed_application_goes_through_the_usual_pipeline()
    {
        await GrantAsync(Agent, "coffee");
        var sent = await SentAsync("coffee", Express);
        await _loans.ConfirmDraftAsync(Inn("coffee"), sent.Id, Consents, 1, "Клиент", Ct);
        var pipeline = new PipelineProcessor(_repository, _gateway, new DecisionEngine(), _clock, NullLogger<PipelineProcessor>.Instance);
        for (var i = 0; i < 10 && await pipeline.AdvanceAsync(sent.Id, Ct) is StepResult.Advanced; i++) { }
        Assert.NotNull(sent.Decision);
        Assert.Single(await _loans.ListForBackofficeAsync(null, Ct));
        // Решение движка то же, что для заявки самого клиента
        var direct = new AgentChannelTests();
        var own = await direct.SubmitAsync("coffee", Express.Product, Express.Amount, Express.TermMonths);
        var other = new PipelineProcessor(direct._repository, direct._gateway, new DecisionEngine(), direct._clock, NullLogger<PipelineProcessor>.Instance);
        for (var i = 0; i < 10 && await other.AdvanceAsync(own.Id, Ct) is StepResult.Advanced; i++) { }
        Assert.Equal((own.Status, own.Decision!.Score, own.Decision.Limit), (sent.Status, sent.Decision!.Score, sent.Decision.Limit));
    }

    [Fact]
    public async Task Double_confirmation_returns_the_same_application_once_submitted()
    {
        await GrantAsync(Agent, "coffee");
        var sent = await SentAsync("coffee", Express);
        await _loans.ConfirmDraftAsync(Inn("coffee"), sent.Id, Consents, 1, "Клиент", Ct);
        await _loans.ConfirmDraftAsync(Inn("coffee"), sent.Id, Consents, 1, "Клиент", Ct);
        Assert.Single(sent.History, h => h.To == ApplicationStatus.Submitted);
    }

    [Fact]
    public async Task Confirmation_is_refused_when_client_already_has_open_application_for_the_product()
    {
        await GrantAsync(Agent, "coffee");
        var sent = await SentAsync("coffee", Express);
        var own = await SubmitAsync("coffee", ProductCode.Express, 500_000, 12);
        var error = await Assert.ThrowsAsync<DomainException>(() => _loans.ConfirmDraftAsync(Inn("coffee"), sent.Id, Consents, 1, "Клиент", Ct));
        Assert.Contains($"A-{own.Number}", error.Message);
        Assert.Equal(ApplicationStatus.AwaitingClient, sent.Status);
    }

    [Fact]
    public async Task Same_idempotency_key_creates_one_draft_and_does_not_collide_with_client()
    {
        await GrantAsync(Agent, "coffee");
        var first = await _drafts.CreateAsync(Agent, Inn("coffee"), Express, "k1", Ct);
        Assert.Equal(first.Id, (await _drafts.CreateAsync(Agent, Inn("coffee"), Express, "k1", Ct)).Id);
        var own = await _loans.SubmitAsync(Inn("coffee"), new SubmitApplicationCommand(ProductCode.Express, 500_000, 12, "Сам", false, false, Consents, ApplicationSource.Manual), "Клиент", "k1", Ct);
        Assert.NotEqual(first.Id, own.Id);
    }

    [Fact]
    public async Task Agent_uploads_only_on_bank_request()
    {
        await GrantAsync(Agent, "coffee");
        var sent = await SentAsync("coffee", Express);
        var file = new UploadedFile("a.pdf", "application/pdf", "%PDF-1.7"u8.ToArray());
        await Assert.ThrowsAsync<DomainException>(() => _drafts.UploadDocumentAsync(Agent, Inn("coffee"), sent.Id, file, Ct));
    }

    // ---------- Уведомления ----------

    [Fact]
    public async Task Notifications_go_to_the_other_side_without_internal_scores()
    {
        await GrantAsync(Agent, "coffee");
        var sent = await SentAsync("coffee", Express);
        var toClient = Assert.Single(NotificationRules.For(sent, new ApplicationStatusChanged(sent.Id, ApplicationStatus.Draft, ApplicationStatus.AwaitingClient, _clock.GetUtcNow())));
        Assert.Equal((RecipientRole.Client, Inn("coffee")), (toClient.Role, toClient.RecipientId));

        await _loans.ReturnDraftAsync(Inn("coffee"), sent.Id, "Срок", 1, "Клиент", Ct);
        var toAgent = Assert.Single(NotificationRules.For(sent, new ApplicationStatusChanged(sent.Id, ApplicationStatus.AwaitingClient, ApplicationStatus.Draft, _clock.GetUtcNow())));
        Assert.Equal((RecipientRole.Agent, Agent.Id), (toAgent.Role, toAgent.RecipientId));

        foreach (var to in Enum.GetValues<ApplicationStatus>())
            Assert.All(NotificationRules.For(sent, new ApplicationStatusChanged(sent.Id, ApplicationStatus.Scoring, to, _clock.GetUtcNow())),
                n => Assert.DoesNotMatch("PD|балл|грейд", n.Text + n.Title));
    }

    [Fact]
    public async Task Draft_deleted_by_agent_is_silent_for_everyone()
    {
        await GrantAsync(Agent, "coffee");
        var draft = await _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct);
        await _drafts.DeleteAsync(Agent, Inn("coffee"), draft.Id, Ct);
        Assert.Empty(NotificationRules.For(draft, new ApplicationStatusChanged(draft.Id, ApplicationStatus.Draft, ApplicationStatus.Cancelled, _clock.GetUtcNow())));
    }

    // ---------- Задачи, метрики, подсказка ----------

    [Fact]
    public async Task Tasks_show_only_what_waits_for_this_agent()
    {
        await GrantAsync(Agent, "coffee");
        var draft = await _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct);
        var sent = await SentAsync("coffee", new DraftTerms(ProductCode.Growth, 1_500_000, 36, "Ремонт", false, false));
        Assert.Equal([draft.Id], (await _drafts.TasksAsync(Agent, Ct)).Select(t => t.Application.Id));
        await _loans.ReturnDraftAsync(Inn("coffee"), sent.Id, "Дорого", 1, "Клиент", Ct);
        Assert.Equal([StepAction.SendDraft, StepAction.FixDraft], (await _drafts.TasksAsync(Agent, Ct)).Select(t => t.Step.Action).Order());
        Assert.Empty(await _drafts.TasksAsync(Rival, Ct));
    }

    [Fact]
    public async Task Metrics_count_conversion_returns_and_time_to_confirm()
    {
        await GrantAsync(Agent, "coffee");
        await GrantAsync(Agent, "logistics");
        await GrantAsync(Rival, "coffee");
        await _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct); // не отправлен: банку о нём знать рано

        var returned = await SentAsync("coffee", Express);
        _clock.Now += TimeSpan.FromMinutes(5);
        await _loans.ReturnDraftAsync(Inn("coffee"), returned.Id, "Срок", 1, "Клиент", Ct);
        _clock.Now += TimeSpan.FromMinutes(5);
        await _drafts.SendAsync(Agent, Inn("coffee"), returned.Id, Ct);
        _clock.Now += TimeSpan.FromMinutes(10);
        await _loans.ConfirmDraftAsync(Inn("coffee"), returned.Id, Consents, 1, "Клиент", Ct);

        var declined = await SentAsync("logistics", Express);
        await _loans.CancelAsync(declined.Id, "Клиент", Ct);
        await SentAsync("logistics", Express); // ждёт клиента
        await SubmitAsync("logistics", ProductCode.Express, 500_000, 12); // своя заявка клиента в канал не входит

        var stats = AgentChannelMetrics.Of(await _repository.ListAgentChannelAsync(100, Ct), []);
        var agent = Assert.Single(stats.Agents);
        Assert.Equal((3, 1, 1, 1, 1), (agent.Sent, agent.Confirmed, agent.Returned, agent.Declined, agent.Waiting));
        Assert.Equal((0.3333, 0.3333), (agent.Conversion, agent.ReturnRate));
        Assert.Equal(20 * 60, agent.ToConfirm.MedianSeconds); // от первой отправки, с доработкой
        Assert.Null(agent.RejectionRate); // решений ещё нет — не ноль
        Assert.Equal(agent.Sent, stats.Total.Sent);
    }

    [Fact]
    public void Empty_channel_has_no_rates()
    {
        var stats = AgentChannelMetrics.Of([], []);
        Assert.Empty(stats.Agents);
        Assert.Null(stats.Total.Conversion);
    }

    private AgentCopilot Copilot(ILlmClient llm) => new(_drafts,
        new CompanyInsightsService(_gateway, new CashflowForecaster(), new DecisionEngine(), _clock, _repository), llm, _clock, NullLogger<AgentCopilot>.Instance);

    [Fact]
    public async Task J2_R19_agent_cannot_reverse_the_tranche_recommendation_or_invent_one()
    {
        await GrantAsync(Agent, "coffee");
        var inn = Inn("coffee");
        var terms = new DraftTerms(ProductCode.Growth, 10_000_000, 36, "Расширение производства", false, false);
        var result = TrancheAdvisor.Advise(terms.Product, terms.Amount, terms.TermMonths, ProductCatalog.Get(terms.Product).BaseRate,
            terms.Purpose, DateOnly.FromDateTime(_clock.GetUtcNow().DateTime))!;
        var recorded = new TrancheAdviceRecord(result.Advice, result.Benefit, TrancheAdviceChoice.Applied);
        var draft = await _drafts.CreateAsync(Agent, inn, terms with { TrancheAdvice = recorded }, null, Ct);
        var rules = (await Copilot(new DisabledLlmClient()).HintAsync(Agent, inn, draft.Id, Ct)).Points;
        Assert.Contains(rules, p => p.Contains("получать деньги частями") && p.Contains($"{result.Benefit:N2}"));
        var verified = string.Join('\n', rules.Select(p => "- " + p.Replace("Совет по заявке ", "Рекомендация по заявке ")));
        Assert.Equal("llm", (await Copilot(new ScriptedLlm(ScriptedLlm.Say(verified))).HintAsync(Agent, inn, draft.Id, Ct)).Mode);
        var altered = string.Join('\n', rules.Select(p => "- " + p.Replace("получать деньги частями", "получить деньги одной суммой")));
        var reply = await Copilot(new ScriptedLlm(ScriptedLlm.Say(altered))).HintAsync(Agent, inn, draft.Id, Ct);
        Assert.Equal("rules", reply.Mode);
        Assert.Equal(rules, reply.Points);

        var express = await _drafts.CreateAsync(Agent, inn, Express, null, Ct);
        var plain = (await Copilot(new DisabledLlmClient()).HintAsync(Agent, inn, express.Id, Ct)).Points;
        var invented = string.Join('\n', plain.Select(p => "- " + p + " Получайте кредит несколькими платежами."));
        var guarded = await Copilot(new ScriptedLlm(ScriptedLlm.Say(invented))).HintAsync(Agent, inn, express.Id, Ct);
        Assert.Equal(plain, guarded.Points);
    }

    [Fact]
    public async Task Hint_works_without_llm_and_respects_access()
    {
        await GrantAsync(Agent, "coffee");
        var draft = await _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct);
        var hint = await Copilot(new DisabledLlmClient()).HintAsync(Agent, Inn("coffee"), draft.Id, Ct);
        Assert.Equal("rules", hint.Mode);
        Assert.Contains(hint.Points, p => p.StartsWith("Предварительный расчёт"));
        Assert.Contains(hint.Points, p => p.Contains("только клиент"));
        await Assert.ThrowsAsync<NotFoundException>(() => Copilot(new DisabledLlmClient()).HintAsync(Rival, Inn("coffee"), draft.Id, Ct));
    }

    [Theory]
    [InlineData("construction")] // отказ по стоп-фактору
    [InlineData("logistics")]
    public async Task Hint_hides_client_data_and_internal_scores(string persona)
    {
        await GrantAsync(Agent, persona);
        var draft = await _drafts.CreateAsync(Agent, Inn(persona), new DraftTerms(ProductCode.Express, 3_000_000, 24, "Оборудование", false, false), null, Ct);
        var hint = string.Join(' ', (await Copilot(new DisabledLlmClient()).HintAsync(Agent, Inn(persona), draft.Id, Ct)).Points);
        Assert.DoesNotMatch(@"\bPD\b|балл|грейд|DSCR|просроч|ФССП|банкрот|долг", hint);
    }

    [Fact]
    public async Task Hint_from_llm_with_invented_numbers_or_lost_points_is_replaced_by_rules()
    {
        await GrantAsync(Agent, "coffee");
        var draft = await _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct);
        var rules = (await Copilot(new DisabledLlmClient()).HintAsync(Agent, Inn("coffee"), draft.Id, Ct)).Points;

        var honest = await Copilot(new ScriptedLlm(ScriptedLlm.Say(string.Join('\n', rules.Select(r => "- " + r))))).HintAsync(Agent, Inn("coffee"), draft.Id, Ct);
        Assert.Equal("llm", honest.Mode);
        var invented = await Copilot(new ScriptedLlm(ScriptedLlm.Say(string.Join('\n', rules.Select(r => "- " + r + " Одобрят 9 900 000 ₽"))))).HintAsync(Agent, Inn("coffee"), draft.Id, Ct);
        Assert.Equal("rules", invented.Mode);
        var lost = await Copilot(new ScriptedLlm(ScriptedLlm.Say("- Всё хорошо"))).HintAsync(Agent, Inn("coffee"), draft.Id, Ct);
        Assert.Equal("rules", lost.Mode);
        var failed = await Copilot(new ScriptedLlm { Fail = true }).HintAsync(Agent, Inn("coffee"), draft.Id, Ct);
        Assert.Equal(rules, failed.Points);
    }

    [Fact]
    public async Task Hint_survives_source_outage()
    {
        await GrantAsync(Agent, "coffee");
        var draft = await _drafts.CreateAsync(Agent, Inn("coffee"), Express, null, Ct);
        _gateway.BureauDown = true;
        Assert.Contains((await Copilot(new DisabledLlmClient()).HintAsync(Agent, Inn("coffee"), draft.Id, Ct)).Points, p => p.Contains("недоступен"));
    }
}
