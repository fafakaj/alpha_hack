using AlfaVovremya.Domain.Applications;

namespace AlfaVovremya.Domain.Tests;

// Срезы до ответа клиента. Источники, привязка полей и последующие события:
// research/06-real-case-validation.md. Пустые поля действительно неизвестны.
public class PublishedDealTests(ITestOutputHelper output)
{
    [Fact]
    public void Sabirzhanov_hostel_bank_offers_less_than_requested()
    {
        var step = NextSteps.ReviewOffer(ActorRole.Agent, true, new(4_000_000, 1_300_000, null, null));
        AssertClientDecision(step);
        var hint = Normalize(step.Hint);
        Assert.Contains("4 000 000", hint);
        Assert.Contains("1 300 000", hint);
        Assert.Contains("2 700 000", hint);
        Assert.DoesNotContain("мес.", hint);
        Assert.Contains("?", hint);
        Assert.DoesNotContain("клиент отказался", hint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Carrier_sees_first_bank_option_before_deciding_whether_to_continue()
    {
        var step = NextSteps.ReviewOffer(ActorRole.Agent, true, new(5_000_000, 4_500_000, 60, 12));
        AssertClientDecision(step);
        var hint = Normalize(step.Hint);
        Assert.Contains("4 500 000", hint);
        Assert.Contains("60 мес.", hint);
        Assert.Contains("12 мес.", hint);
        Assert.Contains("платёж", hint, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("залог не подошёл", hint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Finopolia_contract_bank_offers_more_than_requested()
    {
        var step = NextSteps.ReviewOffer(ActorRole.Agent, false, new(5_000_000, 10_000_000, null, null));
        AssertClientDecision(step);
        var hint = Normalize(step.Hint);
        Assert.Contains("5 000 000", hint);
        Assert.Contains("10 000 000", hint);
        Assert.Contains("нужна", hint, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("не хватает", hint);
        Assert.DoesNotContain("второй контракт", hint);
    }

    [Fact]
    public void Fodo_22_june_analyst_requests_the_mortgage_agreement_and_payment_schedule()
    {
        // Названия двух документов в пересказе участника, не стенограмма.
        var request = "Договор ипотеки на квартиру и график платежей";
        var step = NextSteps.ReviewDocumentRequest(ActorRole.Agent, request, agentCanUpload: false);
        output.WriteLine(step.Hint);
        Assert.Equal(Turn.Client, step.Turn);
        Assert.False(step.Yours);
        Assert.Contains(request, step.Hint);
        Assert.DoesNotContain("Загрузите сами", step.Hint);
        Assert.DoesNotContain("6 месяцев", step.Hint);
    }

    private static string Normalize(string text) => text.Replace('\u00a0', ' ').Replace('\u202f', ' ');

    [Fact]
    public void Receptor_owners_receive_a_direct_request_for_full_financial_statements()
    {
        // «Ведомости», 08.06.2018. На срезе банк обратился к владельцам, период отчётности не указан.
        var step = NextSteps.ReviewDocumentRequest(ActorRole.Agent, "Полная финансовая отчетность", agentCanUpload: false);
        output.WriteLine(step.Hint);
        Assert.Equal(Turn.Client, step.Turn);
        Assert.False(step.Yours);
        Assert.Equal(StepAction.None, step.Action);
        Assert.Contains("Полная финансовая отчетность", step.Hint);
        Assert.Contains("передаёт клиент", step.Hint);
        Assert.DoesNotContain("месяц", step.Hint);
        Assert.DoesNotContain("фонд", step.Hint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Carrier_can_also_compare_the_second_bank_option()
    {
        // Второй вариант того же банка в рассказе коммерческого директора.
        var step = NextSteps.ReviewOffer(ActorRole.Agent, true, new(5_000_000, 2_000_000, 60, 24));
        AssertClientDecision(step);
        var hint = Normalize(step.Hint);
        Assert.Contains("2 000 000", hint);
        Assert.Contains("3 000 000", hint);
        Assert.Contains("24 мес.", hint);
        Assert.Contains("?", hint);
        Assert.DoesNotContain("клиент отказался", hint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Fodo_waits_while_bank_checks_the_application_on_june_16()
    {
        var step = AgentStepAt(ApplicationStatus.Validation, new DateOnly(2017, 6, 16));
        Assert.Equal(Turn.Bank, step.Turn);
        Assert.Equal(StepAction.None, step.Action);
        Assert.DoesNotContain("попросите клиента", step.Hint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Ershov_has_already_declined_the_psb_offer_by_the_interview()
    {
        var step = AgentStepAt(ApplicationStatus.Cancelled, new DateOnly(2020, 6, 26));
        Assert.Equal(Turn.Nobody, step.Turn);
        Assert.Equal(StepAction.None, step.Action);
        Assert.Contains("Завершите напоминания", step.Hint);
        Assert.DoesNotContain("подготовьте новую", step.Hint, StringComparison.OrdinalIgnoreCase);
    }

    // Снимок как при чтении из хранилища: этим двум веткам нужен только статус.
    // Источники не содержат ИНН, согласий и продукта каталога проекта. Не создаём под них вымышленные сделки.
    private NextStep AgentStepAt(ApplicationStatus status, DateOnly asOf)
    {
        var app = (LoanApplication)Activator.CreateInstance(typeof(LoanApplication), nonPublic: true)!;
        typeof(LoanApplication).GetProperty(nameof(LoanApplication.Status))!.SetValue(app, status);
        var step = NextSteps.For(app, ActorRole.Agent, new DateTimeOffset(asOf, TimeOnly.MinValue, TimeSpan.Zero));
        output.WriteLine($"{step.Turn} / {step.Action}: {step.Hint}");
        return step;
    }

    private void AssertClientDecision(NextStep step)
    {
        output.WriteLine($"{step.Turn} / {step.Action}: {step.Hint}");
        Assert.Equal(Turn.Client, step.Turn);
        Assert.False(step.Yours);
        Assert.Equal(StepAction.None, step.Action);
    }
}
