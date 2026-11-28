using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlfaVovremya.Application.Tests;

public class PipelineTests
{
    private readonly FixedTimeProvider _clock = new();
    private readonly InMemoryApplicationRepository _repository = new();
    private readonly FakeBorrowerGateway _gateway;
    private readonly LoanApplicationService _service;
    private readonly PipelineProcessor _pipeline;

    public PipelineTests()
    {
        _gateway = new FakeBorrowerGateway(_clock);
        _service = new LoanApplicationService(_repository, _gateway, new DocumentPolicy(), _clock);
        _pipeline = new PipelineProcessor(_repository, _gateway, new DecisionEngine(), _clock, NullLogger<PipelineProcessor>.Instance);
    }

    private Task<LoanApplication> SubmitAsync(string persona, ProductCode product, decimal amount, int term, string? key = null) =>
        _service.SubmitAsync(
            SeedPersonas.Get(persona).Inn,
            new SubmitApplicationCommand(product, amount, term, "Тест", false, false, new ConsentSet(true, true, true), ApplicationSource.Manual),
            "Клиент",
            key,
            CancellationToken.None);

    private async Task RunPipelineAsync(Guid id, int maxSteps = 10)
    {
        for (var i = 0; i < maxSteps; i++)
        {
            var result = await _pipeline.AdvanceAsync(id, CancellationToken.None);
            if (result is not StepResult.Advanced) return;
        }
    }

    [Fact]
    public async Task Account_profile_from_validation_is_reused_on_enrichment()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        await RunPipelineAsync(app.Id);

        Assert.Equal(ApplicationStatus.Approved, app.Status);
        Assert.Equal(1, _gateway.Calls(EnrichmentSources.Account)); // проверка уже спросила РКО — обогащение не спрашивает ещё раз
        Assert.Equal(SeedPersonas.Get("coffee").Account, app.Snapshot!.Account);
    }

    [Fact]
    public async Task Radar_overdraft_goes_from_submit_to_disbursement()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        await RunPipelineAsync(app.Id);
        Assert.Equal(ApplicationStatus.Approved, app.Status);
        Assert.Equal(DecisionMaker.Auto, app.Decision!.DecidedBy);

        await _service.AcceptOfferAsync(app.Id, "Клиент", CancellationToken.None);
        await _service.SignAsync(app.Id, "Клиент", CancellationToken.None);
        await RunPipelineAsync(app.Id);

        Assert.Equal(ApplicationStatus.Disbursed, app.Status);
        Assert.Equal(
            [ApplicationStatus.Submitted, ApplicationStatus.Validation, ApplicationStatus.Enrichment, ApplicationStatus.Scoring, ApplicationStatus.Approved, ApplicationStatus.OfferAccepted, ApplicationStatus.Signing, ApplicationStatus.Disbursed],
            app.History.Select(h => h.To).ToArray());
    }

    [Fact]
    public async Task Client_of_other_bank_is_asked_for_statement_then_approved()
    {
        var app = await SubmitAsync("retail", ProductCode.Express, 1_000_000, 24);
        await RunPipelineAsync(app.Id);
        Assert.Equal(ApplicationStatus.NeedInfo, app.Status);

        var persona = SeedPersonas.Get("retail");
        var statement = DemoStatement.Build(persona.Registration, persona.Account, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime));
        await _service.UploadDocumentAsync(app.Id, new UploadedFile("kl_to_1c.txt", "text/plain", statement), "Клиент", CancellationToken.None);
        await RunPipelineAsync(app.Id);

        Assert.Equal(ApplicationStatus.Approved, app.Status);
    }

    [Fact]
    public async Task Pipeline_request_for_statement_is_not_from_analyst()
    {
        var app = await SubmitAsync("retail", ProductCode.Express, 1_000_000, 24);
        await RunPipelineAsync(app.Id);

        Assert.Equal(ApplicationStatus.NeedInfo, app.Status);
        Assert.False(app.InfoRequest!.ByAnalyst);
        Assert.Contains("оборотах", app.InfoRequest.What);
    }

    /// <summary>Аналитик просит документы: клиент видит, что именно нужно, а загруженный скан возвращает заявку аналитику, а не на автооценку.</summary>
    [Fact]
    public async Task Analyst_request_for_documents_reaches_client_and_upload_returns_application_to_analyst()
    {
        var app = await SubmitSecuredAsync();
        await _service.DecideAsync(app.Id, UnderwriterVerdict.RequestInfo, "Андеррайтер Е. Волкова", "Отчёт об оценке залога и выписка из ЕГРН", CancellationToken.None);

        Assert.Equal(ApplicationStatus.NeedInfo, app.Status);
        // Время — момент запроса; события одного действия журнал разводит на микросекунды, чтобы сохранить их порядок
        Assert.Equal(new InfoRequest("Отчёт об оценке залога и выписка из ЕГРН", true, _clock.GetUtcNow()), app.InfoRequest! with { At = _clock.GetUtcNow() });
        Assert.True((app.InfoRequest!.At - _clock.GetUtcNow()).Duration() < TimeSpan.FromMilliseconds(1));

        await _service.UploadDocumentAsync(app.Id, new UploadedFile("ЕГРН.jpg", "image/jpeg", [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10]), "Клиент", CancellationToken.None);

        Assert.Equal(ApplicationStatus.ManualReview, app.Status);
        Assert.Null(app.InfoRequest);
        Assert.Contains(app.Documents, d => d.FileName == "ЕГРН.jpg" && d.Kind == DocumentKind.Other);
        Assert.Contains(app.History, h => h.To == ApplicationStatus.ManualReview && h.Note == "Загружен документ: ЕГРН.jpg");
    }

    /// <summary>Второй аналитик не согласен с крупным решением: возвращает его первому с причиной, заявка остаётся у аналитика.</summary>
    [Fact]
    public async Task Second_analyst_returns_large_decision_for_rework()
    {
        var app = await SubmitSecuredAsync();
        await _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер Е. Волкова", null, CancellationToken.None);
        Assert.NotNull(app.PendingDecision);

        await Assert.ThrowsAsync<DomainException>(() =>
            _service.DecideAsync(app.Id, UnderwriterVerdict.ReturnForRework, "Андеррайтер Е. Волкова", "Сам себе", CancellationToken.None));
        await Assert.ThrowsAsync<DomainException>(() =>
            _service.DecideAsync(app.Id, UnderwriterVerdict.ReturnForRework, "Андеррайтер И. Петров", " ", CancellationToken.None));
        await _service.DecideAsync(app.Id, UnderwriterVerdict.ReturnForRework, "Андеррайтер И. Петров", "Проверьте оценку залога", CancellationToken.None);

        Assert.Equal(ApplicationStatus.ManualReview, app.Status);
        Assert.Null(app.PendingDecision);
        Assert.Contains(app.History, h => h.Actor == "Андеррайтер И. Петров" && h.Note == "Вернул на доработку решение «одобрить», предложенное Андеррайтер Е. Волкова: Проверьте оценку залога");
        // Вернуть нечего — второй раз нельзя
        await Assert.ThrowsAsync<DomainException>(() =>
            _service.DecideAsync(app.Id, UnderwriterVerdict.ReturnForRework, "Андеррайтер И. Петров", "Ещё раз", CancellationToken.None));
    }

    [Fact]
    public async Task Analyst_must_say_which_documents_are_needed()
    {
        var app = await SubmitSecuredAsync();

        await Assert.ThrowsAsync<DomainException>(() =>
            _service.DecideAsync(app.Id, UnderwriterVerdict.RequestInfo, "Андеррайтер", "  ", CancellationToken.None));
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);
    }

    [Theory]
    [InlineData("скан.png", "image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 })]
    [InlineData("фото.jpeg", "image/jpeg", new byte[] { 0xFF, 0xD8, 0xFF, 0xE1, 0x00 })]
    [InlineData("договор.pdf", "application/pdf", new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31 })]
    public void Scans_and_photos_are_accepted_as_other_documents(string name, string contentType, byte[] content) =>
        Assert.Equal(DocumentKind.Other, new DocumentPolicy().Validate(new UploadedFile(name, contentType, content)));

    [Theory]
    [InlineData("акт.csv", "text/csv", "дата;сумма")]
    [InlineData("счёт.txt", "text/plain", "счёт")]
    public void Tranche_documents_are_only_pdf_and_scans(string name, string contentType, string content) =>
        Assert.Contains("PDF, JPG или PNG", Assert.Throws<DomainException>(() =>
            new DocumentPolicy().ValidateScan(new UploadedFile(name, contentType, System.Text.Encoding.UTF8.GetBytes(content)))).Message);

    [Fact]
    public void Renamed_file_is_rejected_by_signature() =>
        Assert.Contains("не похоже на PDF", Assert.Throws<DomainException>(() =>
            new DocumentPolicy().ValidateScan(new UploadedFile("счёт.pdf", "application/pdf", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))).Message);

    private async Task<LoanApplication> SubmitSecuredAsync()
    {
        var app = await _service.SubmitAsync(
            SeedPersonas.Get("factory").Inn,
            new SubmitApplicationCommand(ProductCode.Secured, 55_000_000, 120, "Модернизация", true, false, new ConsentSet(true, true, true), ApplicationSource.Manual, SeedPersonas.FactoryPledge),
            "Клиент", null, CancellationToken.None);
        await RunPipelineAsync(app.Id);
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);
        return app;
    }

    /// <summary>Сводка аналитика: долг в других банках (БКИ) + наши выдачи и заявки в работе + эта заявка.</summary>
    [Fact]
    public async Task Client_debt_for_analyst_sums_bureau_bank_and_this_application()
    {
        var overdraft = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        await RunPipelineAsync(overdraft.Id);
        var express = await SubmitAsync("coffee", ProductCode.Express, 1_000_000, 24);
        await RunPipelineAsync(express.Id);

        var debt = await _service.ClientDebtAsync(express, CancellationToken.None);

        Assert.Equal(ApplicationStatus.Approved, overdraft.Status);
        Assert.Equal(express.Snapshot!.Bureau.TotalDebt, debt.Bureau);
        Assert.Equal(overdraft.Decision!.Offer!.Amount, debt.Bank);
        Assert.Equal(1_000_000, debt.Requested);
        Assert.Equal(debt.Bureau + debt.Bank + debt.Requested, debt.Total);
    }

    [Fact]
    public async Task Bureau_outage_keeps_application_waiting_instead_of_failing()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        _gateway.BureauDown = true;
        await RunPipelineAsync(app.Id);
        Assert.Equal(ApplicationStatus.Enrichment, app.Status);

        Assert.Equal(StepResult.RetryLater, await _pipeline.AdvanceAsync(app.Id, CancellationToken.None));
        Assert.Equal(2, app.EnrichmentAttempts);

        _gateway.BureauDown = false;
        await RunPipelineAsync(app.Id);
        Assert.Equal(ApplicationStatus.Approved, app.Status);
        Assert.Contains(app.History, h => h.Note?.Contains("после 2 повторов") == true);
    }

    [Fact]
    public async Task Retry_after_bureau_outage_asks_only_sources_that_did_not_answer()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        _gateway.BureauDown = true;
        await RunPipelineAsync(app.Id);
        Assert.Equal(StepResult.RetryLater, await _pipeline.AdvanceAsync(app.Id, CancellationToken.None));
        Assert.Equal(2, app.EnrichmentAttempts);
        Assert.Equal([EnrichmentSources.Bureau], app.PartialSnapshot!.Missing);

        _gateway.BureauDown = false;
        await RunPipelineAsync(app.Id);

        Assert.Equal(ApplicationStatus.Approved, app.Status);
        Assert.Equal(1, _gateway.Calls(EnrichmentSources.Registry));
        Assert.Equal(1, _gateway.Calls(EnrichmentSources.RiskFlags));
        Assert.Equal(1, _gateway.Calls(EnrichmentSources.Statements));
        Assert.Equal(1, _gateway.Calls(EnrichmentSources.Account));
        Assert.Equal(3, _gateway.Calls(EnrichmentSources.Bureau));
        Assert.Null(app.PartialSnapshot);
        Assert.Contains(app.History, h => h.Note == "БКИ не отвечает — повторяем запрос");
    }

    /// <summary>У ИП реестр — ЕГРИП, а вместо бухотчётности ГИР БО — декларация в ФНС: журнал называет источники так, как у этой формы.</summary>
    [Theory]
    [InlineData("coffee", "ЕГРИП, ФНС: декларация ИП, «Прозрачный бизнес», БКИ, обороты", "ФНС: декларация ИП не отвечает — повторяем запрос")]
    [InlineData("logistics", "ЕГРЮЛ, ГИР БО, «Прозрачный бизнес», БКИ, обороты", "ГИР БО не отвечает — повторяем запрос")]
    public async Task Enrichment_log_names_sources_by_company_form(string persona, string collected, string retry)
    {
        var app = await SubmitAsync(persona, ProductCode.Express, 1_000_000, 12);
        await RunPipelineAsync(app.Id);
        Assert.Contains(app.History, h => h.To == ApplicationStatus.Scoring && h.Note == collected);

        // Вторая заявка — на другой продукт: по одному продукту двух заявок сразу не бывает
        var retried = persona == "coffee"
            ? await SubmitAsync(persona, ProductCode.Overdraft, 450_000, 12)
            : await SubmitAsync(persona, ProductCode.Growth, 5_000_000, 36);
        _gateway.Down[EnrichmentSources.Statements] = true;
        await RunPipelineAsync(retried.Id);
        Assert.Contains(retried.History, h => h.Note == retry);
    }

    [Fact]
    public async Task Successful_bureau_answer_is_not_requested_again_when_other_source_fails()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        _gateway.Down[EnrichmentSources.Statements] = true;
        _gateway.Down[EnrichmentSources.RiskFlags] = true;
        await RunPipelineAsync(app.Id);
        Assert.Contains(app.History, h => h.Note == "«Прозрачный бизнес», ФНС: декларация ИП не отвечают — повторяем запрос");

        _gateway.Down.Clear();
        await RunPipelineAsync(app.Id);

        Assert.Equal(ApplicationStatus.Approved, app.Status);
        Assert.Equal(1, _gateway.Calls(EnrichmentSources.Bureau)); // полный запрос в БКИ — один, кредитная история не «засоряется»
        Assert.Equal(2, _gateway.Calls(EnrichmentSources.Statements));
    }

    [Fact]
    public async Task Exhausted_retries_make_application_visible_and_analyst_can_resume_it()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        _gateway.BureauDown = true;
        await RunPipelineAsync(app.Id);

        await _pipeline.MarkStalledAsync(app.Id, sourceUnavailable: true, CancellationToken.None);

        Assert.True(app.IsStalled);
        Assert.Equal("БКИ не отвечает", app.StallReason);
        Assert.Equal(app.StallMessage, app.History[^1].Note);
        Assert.StartsWith("Проверка задерживается: БКИ не отвечает. Специалист банка", app.StallMessage);
        Assert.Same(app, Assert.Single(await _service.ListStalledAsync(CancellationToken.None)));

        _gateway.BureauDown = false;
        await _service.RetryPipelineAsync(app.Id, "Андеррайтер Иванова", CancellationToken.None);
        Assert.False(app.IsStalled);
        Assert.Contains(app.History, h => h.Actor == "Андеррайтер Иванова" && h.Note == "Проверка перезапущена");
        Assert.Empty(await _service.ListStalledAsync(CancellationToken.None));

        await RunPipelineAsync(app.Id);
        Assert.Equal(ApplicationStatus.Approved, app.Status);
    }

    [Fact]
    public async Task Moving_application_cannot_be_restarted_by_analyst()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        await Assert.ThrowsAsync<DomainException>(() => _service.RetryPipelineAsync(app.Id, "Андеррайтер", CancellationToken.None));
    }

    [Fact]
    public async Task Stalled_application_cancelled_by_client_leaves_attention_list()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        await _pipeline.MarkStalledAsync(app.Id, sourceUnavailable: false, CancellationToken.None);
        Assert.Equal("техническая ошибка при обработке", app.StallReason);

        await _service.CancelAsync(app.Id, "Клиент", CancellationToken.None);

        Assert.False(app.IsStalled);
        Assert.Null(app.StalledAt);
        Assert.Empty(await _service.ListStalledAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Step_message_for_status_already_passed_is_skipped()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        Assert.Equal(StepResult.Advanced, await _pipeline.AdvanceAsync(app.Id, CancellationToken.None, ApplicationStatus.Submitted));

        // Повтор сообщения SUBMITTED после истёкшей аренды: заявка уже в VALIDATION, шаг не выполняется второй раз
        Assert.Equal(StepResult.Skipped, await _pipeline.AdvanceAsync(app.Id, CancellationToken.None, ApplicationStatus.Submitted));
        Assert.Equal(ApplicationStatus.Validation, app.Status);
        Assert.Equal(2, app.History.Count);
    }

    [Fact]
    public async Task Same_idempotency_key_returns_same_application()
    {
        var first = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12, key: "k-1");
        var second = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12, key: "k-1");
        Assert.Same(first, second);
    }

    [Fact]
    public async Task Offer_is_valid_for_30_days_after_decision()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        await RunPipelineAsync(app.Id);
        Assert.Equal(ApplicationStatus.Approved, app.Status);
        Assert.Equal(_clock.GetUtcNow().AddDays(LoanApplication.OfferValidDays), app.Decision!.Offer!.ValidUntil);

        // Через 31 день поток и долги клиента могли измениться — старые условия принять нельзя
        _clock.Now = _clock.Now.AddDays(31);
        var error = await Assert.ThrowsAsync<DomainException>(() => _service.AcceptOfferAsync(app.Id, "Клиент", CancellationToken.None));
        Assert.Contains("Условия устарели", error.Message);
        Assert.Equal(ApplicationStatus.Approved, app.Status);
    }

    [Fact]
    public async Task Expired_offer_cannot_be_signed_either()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        await RunPipelineAsync(app.Id);
        await _service.AcceptOfferAsync(app.Id, "Клиент", CancellationToken.None);

        // Принял в последний день, подписывает через неделю: подпись — тоже согласие на условия, они устарели
        _clock.Now = _clock.Now.AddDays(LoanApplication.OfferValidDays + 7);
        var error = await Assert.ThrowsAsync<DomainException>(() => _service.SignAsync(app.Id, "Клиент", CancellationToken.None));
        Assert.Contains("Условия устарели", error.Message);
        Assert.Equal(ApplicationStatus.OfferAccepted, app.Status);
    }

    [Fact]
    public async Task Offer_can_be_accepted_on_its_last_day()
    {
        var app = await SubmitAsync("coffee", ProductCode.Overdraft, 450_000, 12);
        await RunPipelineAsync(app.Id);

        _clock.Now = _clock.Now.AddDays(LoanApplication.OfferValidDays);
        await _service.AcceptOfferAsync(app.Id, "Клиент", CancellationToken.None);
        Assert.Equal(ApplicationStatus.OfferAccepted, app.Status);
    }

    [Fact]
    public async Task Request_for_documents_on_large_application_needs_one_signature()
    {
        var factory = SeedPersonas.Get("factory");
        var app = await _service.SubmitAsync(
            factory.Inn,
            new SubmitApplicationCommand(ProductCode.Secured, 55_000_000, 120, "Модернизация", true, false, new ConsentSet(true, true, true), ApplicationSource.Manual, SeedPersonas.FactoryPledge),
            "Клиент", null, CancellationToken.None);
        await RunPipelineAsync(app.Id);

        // «Четыре глаза» — для решений о деньгах; запрос документов денег не выдаёт
        await _service.DecideAsync(app.Id, UnderwriterVerdict.RequestInfo, "Андеррайтер Е. Волкова", "Нужна оценка залога", CancellationToken.None);

        Assert.Equal(ApplicationStatus.NeedInfo, app.Status);
        Assert.Null(app.PendingDecision);
        Assert.DoesNotContain(app.History, h => h.Note?.Contains("вторая подпись", StringComparison.OrdinalIgnoreCase) == true);
    }

    [Fact]
    public async Task Underwriter_decides_large_secured_loan()
    {
        var factory = SeedPersonas.Get("factory");
        var app = await _service.SubmitAsync(
            factory.Inn,
            new SubmitApplicationCommand(ProductCode.Secured, 55_000_000, 120, "Модернизация", true, false, new ConsentSet(true, true, true), ApplicationSource.Manual, SeedPersonas.FactoryPledge),
            "Клиент", null, CancellationToken.None);
        await RunPipelineAsync(app.Id);
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);

        await _service.DecideAsync(app.Id, UnderwriterVerdict.CounterOffer, "Андеррайтер", "Снижаем до 70%", CancellationToken.None);
        Assert.Equal(ApplicationStatus.CounterOffer, app.Status);
        Assert.Equal(DecisionMaker.Underwriter, app.Decision!.DecidedBy);
        Assert.Equal(38_500_000, app.Decision.Offer!.Amount);
        // Совет автооценки «заявку смотрит аналитик» после решения аналитика устарел
        Assert.DoesNotContain(app.Decision.Advice, a => a.Contains("смотрит кредитный аналитик"));
        Assert.Contains(app.Decision.Advice, a => a.Contains("38,5 млн"));
    }

    private async Task<LoanApplication> FactoryInManualReviewAsync()
    {
        var app = await _service.SubmitAsync(
            SeedPersonas.Get("factory").Inn,
            new SubmitApplicationCommand(ProductCode.Secured, 55_000_000, 120, "Модернизация", true, false, new ConsentSet(true, true, true), ApplicationSource.Manual, SeedPersonas.FactoryPledge),
            "Клиент", null, CancellationToken.None);
        await RunPipelineAsync(app.Id);
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);
        return app;
    }

    [Fact]
    public async Task Decision_from_50_million_needs_a_second_underwriter()
    {
        var app = await FactoryInManualReviewAsync();

        await _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер Е. Волкова", "Залог покрывает", CancellationToken.None);
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);
        Assert.Equal("Андеррайтер Е. Волкова", app.PendingDecision!.ProposedBy);

        // Сам себе вторую подпись не ставит
        await Assert.ThrowsAsync<DomainException>(() =>
            _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер Е. Волкова", null, CancellationToken.None));

        await _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер И. Петров", null, CancellationToken.None);
        Assert.Equal(ApplicationStatus.Approved, app.Status);
        Assert.Null(app.PendingDecision);
        Assert.Contains(app.History, h => h.Actor == "Андеррайтер И. Петров" && h.Note!.Contains("Вторая подпись"));
    }

    [Fact]
    public async Task Second_signature_is_checked_by_login_not_by_display_name()
    {
        // Имя в учётке задаёт администратор: два аналитика могут быть «Е. Волкова», а один — сменить имя
        var app = await FactoryInManualReviewAsync();
        await _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер Е. Волкова", "Залог покрывает", CancellationToken.None, login: "volkova");

        await Assert.ThrowsAsync<DomainException>(() =>
            _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер Е. Волкова-Петрова", null, CancellationToken.None, login: "volkova"));
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);

        await _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер Е. Волкова", null, CancellationToken.None, login: "volkova2");
        Assert.Equal(ApplicationStatus.Approved, app.Status);
    }

    [Fact]
    public async Task Second_signature_with_explicit_same_terms_confirms_approval_without_terms()
    {
        var app = await FactoryInManualReviewAsync();
        await _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер Е. Волкова", null, CancellationToken.None);
        // Второй аналитик шлёт те же условия явно — так их показывает бэк-офис в pendingDecision
        await _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер И. Петров", null, CancellationToken.None,
            new UnderwriterTerms(app.Amount, app.TermMonths, app.Decision!.Offer!.Rate));
        Assert.Equal(ApplicationStatus.Approved, app.Status);
    }

    [Fact]
    public async Task J2_counteroffer_plan_round_trips_through_the_second_signature()
    {
        var app = await FactoryInManualReviewAsync();
        var rate = ProductCatalog.Get(ProductCode.Secured).BaseRate + 0.02m;
        AlfaVovremya.Domain.Lending.PlannedTranche[] plan = [new(1, 25_000_000, 0, "Станки", "Договор"), new(2, 30_000_000, 4, "Монтаж", "Акт")];
        var terms = new UnderwriterTerms(55_000_000, 120, rate, plan);
        await _service.DecideAsync(app.Id, UnderwriterVerdict.CounterOffer, "Аналитик 1", null, CancellationToken.None, terms);
        var pending = AlfaVovremya.Api.ApplicationDto.From(app).PendingDecision!;
        Assert.Equal(plan, pending.Tranches!.ToArray());
        await _service.DecideAsync(app.Id, pending.Verdict, "Аналитик 2", null, CancellationToken.None, new UnderwriterTerms(pending.Amount, pending.TermMonths, pending.Rate, pending.Tranches));
        Assert.Equal(ApplicationStatus.CounterOffer, app.Status);
        Assert.Equal(plan, app.Decision!.Offer!.Tranches!.ToArray());
    }

    [Fact]
    public async Task Other_terms_from_the_second_underwriter_are_a_new_proposal()
    {
        var app = await FactoryInManualReviewAsync();
        await _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер Е. Волкова", null, CancellationToken.None);
        var rate = ProductCatalog.Get(ProductCode.Secured).BaseRate + 0.02m;
        await _service.DecideAsync(app.Id, UnderwriterVerdict.CounterOffer, "Андеррайтер И. Петров", null, CancellationToken.None, new UnderwriterTerms(55_000_000, 120, rate));
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);
        Assert.Equal("Андеррайтер И. Петров", app.PendingDecision!.ProposedBy);
    }

    [Fact]
    public async Task Small_manual_decision_needs_one_signature_and_cannot_exceed_model_limit()
    {
        var app = await FactoryInManualReviewAsync();
        var limit = app.Decision!.Limit;
        await Assert.ThrowsAsync<DomainException>(() =>
            _service.DecideAsync(app.Id, UnderwriterVerdict.CounterOffer, "Андеррайтер", null, CancellationToken.None, new UnderwriterTerms(limit + 100_000, 60, null)));
        await _service.DecideAsync(app.Id, UnderwriterVerdict.CounterOffer, "Андеррайтер", null, CancellationToken.None, new UnderwriterTerms(30_000_000, 120, null));
        Assert.Equal(ApplicationStatus.CounterOffer, app.Status);
    }

    [Fact]
    public async Task Underwriter_sets_own_counter_offer_terms_within_product_policy()
    {
        var factory = SeedPersonas.Get("factory");
        var app = await _service.SubmitAsync(
            factory.Inn,
            new SubmitApplicationCommand(ProductCode.Secured, 55_000_000, 120, "Модернизация", true, false, new ConsentSet(true, true, true), ApplicationSource.Manual, SeedPersonas.FactoryPledge),
            "Клиент", null, CancellationToken.None);
        await RunPipelineAsync(app.Id);

        // Ставка за пределами коридора продукта и сумма больше запроса — отклоняются, заявка остаётся у аналитика
        await Assert.ThrowsAsync<DomainException>(() =>
            _service.DecideAsync(app.Id, UnderwriterVerdict.CounterOffer, "Андеррайтер", null, CancellationToken.None, new UnderwriterTerms(45_000_000, 96, 0.60m)));
        await Assert.ThrowsAsync<DomainException>(() =>
            _service.DecideAsync(app.Id, UnderwriterVerdict.CounterOffer, "Андеррайтер", null, CancellationToken.None, new UnderwriterTerms(70_000_000, null, null)));
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);

        var rate = ProductCatalog.Get(ProductCode.Secured).BaseRate + 0.02m;
        await _service.DecideAsync(app.Id, UnderwriterVerdict.CounterOffer, "Андеррайтер", "45 млн на 8 лет", CancellationToken.None, new UnderwriterTerms(45_000_000, 96, rate));
        Assert.Equal(ApplicationStatus.CounterOffer, app.Status);
        Assert.Equal(45_000_000, app.Decision!.Offer!.Amount);
        Assert.Equal(96, app.Decision.Offer.TermMonths);
        Assert.Equal(rate, app.Decision.Offer.Rate);
    }

    [Theory]
    [InlineData("virus.exe", "application/octet-stream")]
    [InlineData("fake.pdf", "application/pdf")]
    [InlineData("fake.png", "image/png")]
    [InlineData("fake.jpg", "image/jpeg")]
    public async Task Unsafe_documents_are_rejected(string name, string contentType)
    {
        var app = await SubmitAsync("retail", ProductCode.Express, 1_000_000, 24);
        await RunPipelineAsync(app.Id);
        var content = new byte[] { 0x4D, 0x5A, 0x00, 0x01 }; // сигнатура EXE, а не PDF
        await Assert.ThrowsAsync<DomainException>(() =>
            _service.UploadDocumentAsync(app.Id, new UploadedFile(name, contentType, content), "Клиент", CancellationToken.None));
    }
}
