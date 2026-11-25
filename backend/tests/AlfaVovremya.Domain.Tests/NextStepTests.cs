using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Domain.Tests;

/// <summary>«Чей ход и что делать» — на все статусы и роли.</summary>
public class NextStepTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly AgentRef Agent = new("agent-1", "Ирина Соколова", "Брокер «Опора»");
    private static readonly DraftTerms Terms = new(ProductCode.Express, 1_000_000, 24, "Оборудование", false, false);
    private static readonly ActorRole[] Viewers = [ActorRole.Client, ActorRole.Agent, ActorRole.Underwriter];

    private static LoanApplication Draft() => LoanApplication.CreateDraft(new Inn("165552601875"), Agent, Terms, null, Now);

    [Theory]
    [InlineData("Из колл центра позвонили почти сразу, запросили выписку", Turn.Agent, true)]
    [InlineData("все документы подписали, заявка ушла на рассмотрение.", Turn.Bank, false)]
    public void Previously_unclassified_bank_notes_keep_their_history_and_get_the_current_step(string note, Turn owner, bool task)
    {
        var a = In(ApplicationStatus.ManualReview);
        a.RecordCollateralReview(CollateralFinding.ClarifyMessage, note, "Банк", "bank", Now);
        var step = NextSteps.For(a, ActorRole.Agent, Now);
        Assert.Equal(owner, step.Turn);
        Assert.Equal(task, step.Yours);
        Assert.Equal(CollateralFinding.ClarifyMessage, a.CurrentCollateralReview()!.CollateralFinding);
    }

    [Theory]
    [InlineData("Не запрашивали выписку", CollateralFinding.ClarifyMessage)]
    [InlineData("Если банк запросит выписку, пришлите выписку", CollateralFinding.ClarifyMessage)]
    [InlineData("Клиент попросил выписку", CollateralFinding.ClarifyMessage)]
    [InlineData("Запросили выписку из ЕГРН", CollateralFinding.RequiredDocument)]
    [InlineData("Пришлите налоговую декларацию", CollateralFinding.RequiredDocument)]
    [InlineData("Банк запросил выписку?", CollateralFinding.ClarifyMessage)]
    public void Document_requests_preserve_the_document_type_and_uncertainty(string note, CollateralFinding expected) =>
        Assert.Equal(expected, BankMessage.Interpret(note));

    private static LoanApplication In(ApplicationStatus status, bool agentChannel = true)
    {
        var a = agentChannel
            ? Draft()
            : LoanApplication.Submit(new Inn("165552601875"), ProductCode.Express, 1_000_000, 24, "Товар", false, false, new ConsentSet(true, true, true), ApplicationSource.Manual, "Клиент", null, Now);
        typeof(LoanApplication).GetProperty(nameof(LoanApplication.Status))!.SetValue(a, status);
        return a;
    }

    [Fact]
    public void Rescheduling_keeps_the_previous_promise_in_history_and_a_new_bank_reply_ends_waiting()
    {
        var a = In(ApplicationStatus.ManualReview);
        var first = new ContactAgreement(Turn.Bank, "кабинет", "Срок указан при звонке", Now.AddHours(2), null);
        var later = first with { Evidence = "Банк сообщил новый срок", PromisedAt = Now.AddHours(4), CheckAt = Now.AddHours(1) };
        a.SetContact(Agent, first, a.UpdatedAt, Now);
        a.SetContact(Agent, later, a.UpdatedAt, Now.AddMinutes(1));
        Assert.Equal(new[] { first, later }, a.History.Where(e => e.Contact is not null).OrderBy(e => e.At).Select(e => e.Contact));
        var check = NextSteps.For(a, ActorRole.Agent, Now.AddHours(2));
        Assert.Equal("Время внутренней проверки", check.Title);
        a.RecordCollateralReview(CollateralFinding.AwaitBank, "Пожалуйста, ожидайте ответа в чате поддержки", "Банк", "bank", Now.AddHours(3));
        Assert.Null(a.CurrentContact());
        Assert.Contains("Срок ответа в карточке не указан", NextSteps.For(a, ActorRole.Agent, Now.AddHours(5)).Hint);
    }

    [Fact]
    public void Bank_reference_checks_applicant_and_card_independently()
    {
        var a = In(ApplicationStatus.ManualReview);
        Assert.Throws<DomainException>(() => a.RecordCollateralReview(CollateralFinding.ClarifyMessage,
            $"Отказали по A-{a.Number}, ИНН заявителя 7707083893", "Банк", "bank", Now));
        Assert.Null(a.CurrentCollateralReview());
        a.RecordCollateralReview(CollateralFinding.ClarifyMessage, $"Отказали по A-{a.Number}, ИНН заявителя {a.CompanyInn}", "Банк", "bank", Now);
        Assert.Contains("Номер совпадает", NextSteps.For(a, ActorRole.Agent, Now).Hint);
        Assert.Equal(ApplicationStatus.ManualReview, a.Status);
    }

    private static readonly Dictionary<ApplicationStatus, (Turn Turn, StepAction Client, StepAction Agent, StepAction Bank)> Expected = new()
    {
        [ApplicationStatus.Draft] = (Turn.Agent, StepAction.None, StepAction.SendDraft, StepAction.None),
        [ApplicationStatus.AwaitingClient] = (Turn.Client, StepAction.ConfirmDraft, StepAction.None, StepAction.None),
        [ApplicationStatus.Submitted] = (Turn.Bank, StepAction.None, StepAction.None, StepAction.None),
        [ApplicationStatus.Validation] = (Turn.Bank, StepAction.None, StepAction.None, StepAction.None),
        [ApplicationStatus.NeedInfo] = (Turn.Client, StepAction.UploadDocuments, StepAction.UploadDocuments, StepAction.None),
        [ApplicationStatus.Enrichment] = (Turn.Bank, StepAction.None, StepAction.None, StepAction.None),
        [ApplicationStatus.Scoring] = (Turn.Bank, StepAction.None, StepAction.None, StepAction.None),
        [ApplicationStatus.ManualReview] = (Turn.Bank, StepAction.None, StepAction.None, StepAction.Decide),
        [ApplicationStatus.Approved] = (Turn.Client, StepAction.AcceptOffer, StepAction.None, StepAction.None),
        [ApplicationStatus.CounterOffer] = (Turn.Client, StepAction.AcceptOffer, StepAction.None, StepAction.None),
        [ApplicationStatus.OfferAccepted] = (Turn.Client, StepAction.SignContract, StepAction.None, StepAction.None),
        [ApplicationStatus.Signing] = (Turn.Bank, StepAction.None, StepAction.None, StepAction.None),
        [ApplicationStatus.Disbursed] = (Turn.Nobody, StepAction.None, StepAction.None, StepAction.None),
        [ApplicationStatus.Rejected] = (Turn.Nobody, StepAction.None, StepAction.None, StepAction.None),
        [ApplicationStatus.Cancelled] = (Turn.Nobody, StepAction.None, StepAction.None, StepAction.None),
    };

    public static TheoryData<ApplicationStatus> Statuses => [.. Enum.GetValues<ApplicationStatus>()];

    [Theory]
    [MemberData(nameof(Statuses))]
    public void Every_status_has_a_step_for_every_role(ApplicationStatus status)
    {
        var (turn, client, agent, bank) = Expected[status];
        var a = In(status);
        var steps = Viewers.ToDictionary(v => v, v => NextSteps.For(a, v, Now));

        Assert.All(steps.Values, s => Assert.Equal(turn, s.Turn)); // чей ход — у всех ролей одинаково
        Assert.Equal((client, agent, bank), (steps[ActorRole.Client].Action, steps[ActorRole.Agent].Action, steps[ActorRole.Underwriter].Action));
        Assert.All(steps.Values, s =>
        {
            Assert.NotEmpty(s.Title);
            Assert.NotEmpty(s.Hint);
            Assert.Equal(s.Action != StepAction.None, s.Yours);
            Assert.DoesNotMatch(@"\bPD\b|балл|грейд", s.Title + s.Hint);
        });
    }

    [Fact]
    public void Agent_never_gets_client_or_bank_decisions()
    {
        StepAction[] forbidden = [StepAction.ConfirmDraft, StepAction.AcceptOffer, StepAction.SignContract, StepAction.Decide, StepAction.SecondSignature, StepAction.RetryPipeline, StepAction.ApplyAgain];
        foreach (var status in Enum.GetValues<ApplicationStatus>())
            Assert.DoesNotContain(NextSteps.For(In(status), ActorRole.Agent, Now).Action, forbidden);
    }

    [Fact]
    public void Returned_draft_tells_agent_what_to_fix_until_it_is_fixed()
    {
        var a = Draft();
        a.SendToClient(Agent, Now);
        a.ReturnToAgent("Нужен срок 36 месяцев", 1, "Клиент", Now.AddMinutes(1));
        var step = NextSteps.For(a, ActorRole.Agent, Now);
        Assert.Equal(StepAction.FixDraft, step.Action);
        Assert.Contains("36 месяцев", step.Hint);

        a.UpdateDraft(Agent, Terms with { TermMonths = 36 }, Now.AddMinutes(2));
        Assert.Equal(StepAction.SendDraft, NextSteps.For(a, ActorRole.Agent, Now).Action);
    }

    [Fact]
    public void Draft_taken_back_by_agent_is_not_returned_by_client()
    {
        var a = Draft();
        a.SendToClient(Agent, Now);
        a.UpdateDraft(Agent, Terms, Now.AddMinutes(1));
        Assert.Equal(StepAction.SendDraft, NextSteps.For(a, ActorRole.Agent, Now).Action);
    }

    [Fact]
    public void Analyst_request_survives_upload_until_the_next_review()
    {
        var a = In(ApplicationStatus.Scoring);
        a.ApplyAutomaticDecision(new Decision(Outcome.ManualReview, 0, RiskClass.B, [], [], 0, null, [], "test", DecisionMaker.Auto), Now);
        a.DecideManually(UnderwriterVerdict.RequestInfo, "Аналитик", "Выписка по счёту с 01.04.2026 по 30.09.2026", Now.AddMinutes(1));
        Assert.Equal(StepAction.UploadDocuments, NextSteps.For(a, ActorRole.Agent, Now).Action);
        var file = new ApplicationDocument(Guid.NewGuid(), "statement.txt", "text/plain", 20, DocumentKind.BankStatement, Now.AddMinutes(2));
        a.AttachDocument(file, Author.Of(Agent), Now.AddMinutes(2));
        var after = NextSteps.For(a, ActorRole.Agent, Now.AddMinutes(2));
        Assert.Equal(Turn.Bank, after.Turn);
        Assert.Contains(file.Id.ToString(), after.Hint);
        Assert.Contains("период файла не установлен", after.Hint);
        Assert.Contains("01.04.2026 по 30.09.2026", after.Hint);
        a.RecordCollateralReview(CollateralFinding.Resolved, "Вопрос закрыт", "Аналитик", "analyst", Now.AddMinutes(3));
        Assert.DoesNotContain(file.Id.ToString(), NextSteps.For(a, ActorRole.Agent, Now.AddMinutes(3)).Hint);
    }

    [Fact]
    public void Documents_of_own_application_are_up_to_client_only() =>
        Assert.False(NextSteps.For(In(ApplicationStatus.NeedInfo, agentChannel: false), ActorRole.Agent, Now).Yours);

    [Fact]
    public void Stalled_pipeline_is_up_to_bank()
    {
        var a = In(ApplicationStatus.Enrichment);
        a.MarkStalled("БКИ не отвечает", Now);
        Assert.Equal(StepAction.RetryPipeline, NextSteps.For(a, ActorRole.Underwriter, Now).Action);
        Assert.False(NextSteps.For(a, ActorRole.Client, Now).Yours);
        Assert.DoesNotContain("БКИ", NextSteps.For(a, ActorRole.Agent, Now).Hint);
    }

    [Fact]
    public void System_is_not_a_viewer() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => NextSteps.For(Draft(), ActorRole.System, Now));
}
