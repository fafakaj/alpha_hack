using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Domain.Tests;

public class AgentDraftTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly Inn Company = new("165552601875");
    private static readonly AgentRef Agent = new("agent-1", "Ирина Соколова", "Брокер «Опора»");
    private static readonly AgentRef Other = new("agent-2", "Павел Дёмин", "Финанс-Партнёр");
    private static readonly DraftTerms Terms = new(ProductCode.Express, 1_000_000, 24, "Оборудование", false, false);
    private static readonly ConsentSet Consents = new(true, true, true);

    private static LoanApplication Draft() => LoanApplication.CreateDraft(Company, Agent, Terms, null, Now);

    [Fact]
    public void Client_draft_keeps_id_and_requires_reviewed_revision_and_consent()
    {
        var id = Guid.NewGuid();
        var app = LoanApplication.CreateClientDraft(Company, id, Terms, ApplicationSource.Manual, "Клиент", Now);
        Assert.True(app.VisibleToClient);
        Assert.Null(app.SubmittedAt);
        Assert.False(app.Consents.CoversSubmission);
        app.EditClientDraft(1, Terms with { Amount = 1_100_000m }, "Клиент", Now.AddMinutes(1));
        Assert.Throws<StaleVersionException>(() => app.EditClientDraft(1, Terms, "Клиент", Now));
        Assert.Throws<StaleVersionException>(() => app.ConfirmByClient(Consents, 1, "Клиент", Now));
        Assert.Throws<DomainException>(() => app.ConfirmByClient(new(false, false, false), 2, "Клиент", Now));
        app.ConfirmByClient(Consents, 2, "Клиент", Now.AddMinutes(2));
        Assert.Equal(id, app.Id);
        Assert.Equal(ApplicationStatus.Submitted, app.Status);
        Assert.Equal(1_100_000m, app.Amount);
    }

    private static LoanApplication Sent()
    {
        var a = Draft();
        a.SendToClient(Agent, Now);
        return a;
    }

    [Fact]
    public void Client_history_records_changes_to_tranche_date_and_document()
    {
        var first = new PlannedTranche(1, 3_000_000, 0, "Аванс", "Договор");
        var second = new PlannedTranche(2, 3_000_000, 3, "Монтаж", "Акт");
        var terms = Terms with { Product = ProductCode.Growth, Amount = 6_000_000, TermMonths = 36, Tranches = [first, second] };
        var draft = LoanApplication.CreateDraft(Company, Agent, terms, null, Now);
        draft.UpdateDraft(Agent, terms with { Tranches = [first, second with { Month = 4, Document = "Смета" }] }, Now);
        var changes = ClientHistory.Of(draft).Where(e => e.Note?.StartsWith("Изменения:") == true).Select(e => e.Note);
        Assert.Equal(["Изменения: редакция 2, транш 2, месяц выдачи: 3 → 4",
            "Изменения: редакция 2, транш 2, документ: Акт → Смета"], changes);
    }

    [Fact]
    public void Draft_is_not_sent_to_bank_and_hidden_from_client()
    {
        var a = Draft();
        Assert.Equal(ApplicationStatus.Draft, a.Status);
        Assert.Null(a.SubmittedAt);
        Assert.False(a.VisibleToClient);
        Assert.False(a.IsInPipeline);
        Assert.Empty(a.DomainEvents);
        Assert.Equal((ActorRole.Agent, "agent-1"), (a.History[0].Role!.Value, a.History[0].ActorId));
    }

    [Fact]
    public void Client_confirms_and_application_enters_pipeline()
    {
        var a = Sent();
        a.ConfirmByClient(Consents, 1, "Клиент", Now.AddHours(1));
        Assert.Equal(ApplicationStatus.Submitted, a.Status);
        Assert.Equal(Now.AddHours(1), a.SubmittedAt);
        Assert.Equal(Consents, a.Consents);
        Assert.Equal(ActorRole.Client, a.History[^1].Role);
        Assert.Contains(a.DomainEvents.OfType<ApplicationStatusChanged>(), e => e.To == ApplicationStatus.Submitted);
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void Confirmation_requires_every_consent(bool bureau, bool personal, bool tax)
    {
        var a = Sent();
        Assert.Throws<DomainException>(() => a.ConfirmByClient(new ConsentSet(bureau, personal, tax), 1, "Клиент", Now));
        Assert.Equal(ApplicationStatus.AwaitingClient, a.Status);
    }

    [Fact]
    public void Agent_edit_after_sending_takes_application_back_and_old_revision_cannot_be_confirmed()
    {
        var a = Sent();
        a.UpdateDraft(Agent, Terms with { Amount = 3_000_000 }, Now);
        Assert.Equal(ApplicationStatus.Draft, a.Status);
        Assert.Throws<StaleVersionException>(() => a.ConfirmByClient(Consents, 1, "Клиент", Now));

        a.SendToClient(Agent, Now);
        Assert.Equal(2, a.DraftRevision);
        Assert.Throws<StaleVersionException>(() => a.ConfirmByClient(Consents, 1, "Клиент", Now));
        Assert.Throws<StaleVersionException>(() => a.ReturnToAgent("Дорого", 1, "Клиент", Now));
        a.ConfirmByClient(Consents, 2, "Клиент", Now);
        Assert.Equal(3_000_000, a.Amount);
    }

    [Fact]
    public void Client_returns_with_comment_and_agent_can_send_again()
    {
        var a = Sent();
        Assert.Throws<DomainException>(() => a.ReturnToAgent("  ", 1, "Клиент", Now));
        a.ReturnToAgent("Нужен срок 36 месяцев", 1, "Клиент", Now);
        Assert.Equal(ApplicationStatus.Draft, a.Status);
        Assert.True(a.VisibleToClient);
        Assert.Contains("36 месяцев", a.History[^1].Note);
        a.UpdateDraft(Agent, Terms with { TermMonths = 36 }, Now);
        Assert.False(a.VisibleToClient);
        // SQL не гарантирует порядок материализации коллекции событий.
        Assert.IsType<List<ApplicationEvent>>(a.History).Reverse();
        Assert.False(a.VisibleToClient);
        a.SendToClient(Agent, Now);
        Assert.Equal(ApplicationStatus.AwaitingClient, a.Status);
    }

    [Fact]
    public void Client_declines_and_agent_deletes()
    {
        var declined = Sent();
        declined.Cancel("Клиент", Now);
        Assert.Equal(ApplicationStatus.Cancelled, declined.Status);
        Assert.Null(declined.SubmittedAt);

        var deleted = Draft();
        deleted.DeleteDraft(Agent, Now);
        Assert.Equal(ApplicationStatus.Cancelled, deleted.Status);
        Assert.Throws<DomainException>(() => Sent().DeleteDraft(Agent, Now)); // отправленную отклоняет клиент
    }

    [Fact]
    public void Other_agent_cannot_touch_the_draft()
    {
        Assert.Throws<DomainException>(() => Draft().UpdateDraft(Other, Terms, Now));
        Assert.Throws<DomainException>(() => Draft().SendToClient(Other, Now));
        Assert.Throws<DomainException>(() => Draft().DeleteDraft(Other, Now));
    }

    [Fact]
    public void Agent_cannot_change_confirmed_application()
    {
        var a = Sent();
        a.ConfirmByClient(Consents, 1, "Клиент", Now);
        Assert.Throws<DomainException>(() => a.UpdateDraft(Agent, Terms, Now));
        Assert.Throws<DomainException>(() => a.SendToClient(Agent, Now));
        Assert.Throws<DomainException>(() => a.DeleteDraft(Agent, Now));
        Assert.Throws<DomainException>(() => a.CloseUnsent("Клиент", "", Now));
    }

    [Fact]
    public void Draft_terms_follow_product_rules()
    {
        Assert.Throws<DomainException>(() => LoanApplication.CreateDraft(Company, Agent, Terms with { Amount = 1 }, null, Now));
        Assert.Throws<DomainException>(() => LoanApplication.CreateDraft(Company, Agent, Terms with { Purpose = " " }, null, Now));
        Assert.Throws<DomainException>(() => LoanApplication.CreateDraft(Company, Agent, new DraftTerms(ProductCode.Secured, 20_000_000, 60, "Цех", true, false), null, Now));
        var a = Draft();
        Assert.Throws<DomainException>(() => a.UpdateDraft(Agent, Terms with { TermMonths = 999 }, Now));
        Assert.Equal((1, 24), (a.DraftRevision, a.TermMonths)); // неверная правка ничего не меняет
    }

    [Fact]
    public void Documents_offer_and_signature_are_impossible_before_confirmation()
    {
        var a = Sent();
        var document = new ApplicationDocument(Guid.NewGuid(), "x.pdf", "application/pdf", 1, DocumentKind.Other, Now);
        Assert.Throws<DomainException>(() => a.AttachDocument(document, Author.Of(Agent), Now));
        Assert.Throws<DomainException>(() => a.AcceptOffer("Клиент", Now));
        Assert.Throws<DomainException>(() => a.Sign("Клиент", Now));
    }

    [Fact]
    public void Client_application_has_no_agent_and_needs_no_confirmation()
    {
        var a = LoanApplication.Submit(Company, ProductCode.Express, 1_000_000, 24, "Товар", false, false, Consents, ApplicationSource.Manual, "Клиент", null, Now);
        Assert.Equal(ApplicationChannel.Direct, a.Channel);
        Assert.Equal(Now, a.SubmittedAt);
        Assert.Throws<DomainException>(() => a.ConfirmByClient(Consents, 0, "Клиент", Now));
        Assert.Throws<DomainException>(() => a.UpdateDraft(Agent, Terms, Now));
    }

    /// <summary>Таблица переходов новых статусов: разрешённое и всё остальное.</summary>
    [Fact]
    public void Transitions_of_unsent_statuses_are_exact()
    {
        var allowed = new Dictionary<ApplicationStatus, ApplicationStatus[]>
        {
            [ApplicationStatus.Draft] = [ApplicationStatus.Submitted, ApplicationStatus.AwaitingClient, ApplicationStatus.Cancelled],
            [ApplicationStatus.AwaitingClient] = [ApplicationStatus.Draft, ApplicationStatus.Submitted, ApplicationStatus.Cancelled],
        };
        foreach (var from in allowed.Keys)
            foreach (var to in Enum.GetValues<ApplicationStatus>())
                Assert.Equal(allowed[from].Contains(to), StatusTransitions.CanMove(from, to));
        // Вернуться в черновик из банка нельзя
        foreach (var from in Enum.GetValues<ApplicationStatus>().Except(allowed.Keys))
            Assert.All(StatusTransitions.NotSent, to => Assert.False(StatusTransitions.CanMove(from, to)));
    }

    [Fact]
    public void Commission_is_only_for_disbursed_agent_application_and_does_not_depend_on_loan_rate()
    {
        Assert.Null(AgentCommission.For(Sent(), Now));
        Assert.Equal(5_000, CommissionPolicy.Calculate(1_000_000));
        Assert.Equal(CommissionPolicy.MaxAmount, CommissionPolicy.Calculate(100_000_000));
    }
}

public class AgentMandateTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly AgentRef Agent = new("agent-1", "Ирина Соколова", "Брокер «Опора»");

    private static AgentMandate Request(MandateRights rights = MandateRights.All, int days = 90) =>
        AgentMandate.Request(Agent, new Inn("165552601875"), rights, days, Now);

    [Fact]
    public void Pending_request_gives_no_access()
    {
        var m = Request();
        Assert.Equal(MandateStatus.Pending, m.StatusAt(Now));
        Assert.False(m.Allows(MandateRights.ViewApplications, Now));
    }

    [Fact]
    public void Confirmed_access_works_until_term_ends()
    {
        var m = Request(days: 30);
        m.Confirm("Клиент", Now.AddDays(1));
        Assert.True(m.Allows(MandateRights.All, Now.AddDays(30)));
        Assert.Equal(MandateStatus.Expired, m.StatusAt(Now.AddDays(31)));
        Assert.False(m.Allows(MandateRights.ViewApplications, Now.AddDays(31)));
        Assert.Throws<DomainException>(() => m.Revoke("Клиент", Now.AddDays(32)));
        m.Expire(Now.AddDays(32));
        Assert.Equal(MandateStatus.Expired, m.Status);
    }

    [Fact]
    public void Access_includes_only_granted_rights()
    {
        var m = Request(MandateRights.ViewApplications);
        m.Confirm("Клиент", Now);
        Assert.True(m.Allows(MandateRights.ViewApplications, Now));
        Assert.False(m.Allows(MandateRights.PrepareApplications, Now));
        Assert.False(m.Allows(MandateRights.UploadDocuments, Now));
    }

    [Fact]
    public void Revoked_access_stops_at_once_and_cannot_be_confirmed_again()
    {
        var m = Request();
        m.Confirm("Клиент", Now);
        m.Revoke("Клиент", Now.AddHours(1));
        Assert.False(m.Allows(MandateRights.ViewApplications, Now.AddHours(1)));
        Assert.Throws<DomainException>(() => m.Confirm("Клиент", Now.AddHours(2)));
        Assert.Throws<DomainException>(() => m.Revoke("Клиент", Now.AddHours(2)));
    }

    [Fact]
    public void Request_without_answer_expires()
    {
        var m = Request();
        Assert.Throws<DomainException>(() => m.Confirm("Клиент", Now.AddDays(AgentMandate.RequestLifetimeDays)));
        Assert.Throws<DomainException>(() => Request().Expire(Now));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(366)]
    public void Term_is_limited(int days) => Assert.Throws<DomainException>(() => Request(days: days));

    [Fact]
    public void Empty_or_unknown_rights_are_rejected()
    {
        Assert.Throws<DomainException>(() => Request(MandateRights.None));
        Assert.Throws<DomainException>(() => Request((MandateRights)8));
    }
}
