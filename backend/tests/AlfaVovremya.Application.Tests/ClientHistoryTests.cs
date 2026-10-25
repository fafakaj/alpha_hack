using AlfaVovremya.Api;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlfaVovremya.Application.Tests;

/// <summary>Журнал заявки: клиент видит человеческий текст вместо балла, PD и грейда, бэк-офис — заметку движка как есть.</summary>
public class ClientHistoryTests
{
    private readonly FixedTimeProvider _clock = new();
    private readonly InMemoryApplicationRepository _repository = new();
    private readonly LoanApplicationService _service;
    private readonly PipelineProcessor _pipeline;

    public ClientHistoryTests()
    {
        var gateway = new FakeBorrowerGateway(_clock);
        _service = new LoanApplicationService(_repository, gateway, new DocumentPolicy(), _clock);
        _pipeline = new PipelineProcessor(_repository, gateway, new DecisionEngine(), _clock, NullLogger<PipelineProcessor>.Instance);
    }

    private async Task<LoanApplication> DecideAsync(string persona, SubmitApplicationCommand command)
    {
        var app = await _service.SubmitAsync(SeedPersonas.Get(persona).Inn, command, "Клиент", null, CancellationToken.None);
        for (var i = 0; i < 10 && await _pipeline.AdvanceAsync(app.Id, CancellationToken.None) is StepResult.Advanced; i++) { }
        return app;
    }

    private static string? EngineNote(ApplicationDto dto) => dto.History.Single(h => h.Actor == LoanApplication.EngineActor).Note;

    [Fact]
    public async Task Automatic_decision_note_is_human_for_client_and_technical_for_backoffice()
    {
        var app = await DecideAsync("coffee",
            new SubmitApplicationCommand(ProductCode.Overdraft, 450_000, 12, "Тест", false, false, new ConsentSet(true, true, true), ApplicationSource.Manual));
        Assert.Equal(ApplicationStatus.Approved, app.Status);

        var client = ApplicationDto.ForClient(app);
        Assert.Equal(ClientHistory.AutomaticDecisionNote, EngineNote(client));
        Assert.DoesNotContain(client.History, h => h.Note is { } n && (n.Contains("Балл") || n.Contains("PD") || n.Contains("грейд")));

        var backoffice = ApplicationDto.From(app);
        Assert.StartsWith($"Балл {app.Decision!.Score}, PD", EngineNote(backoffice));
        Assert.Equal(backoffice.History.Select(h => (h.At, h.To, h.Actor)), client.History.Select(h => (h.At, h.To, h.Actor)));
    }

    [Fact]
    public async Task Manual_review_note_tells_client_about_analyst()
    {
        var app = await DecideAsync("factory",
            new SubmitApplicationCommand(ProductCode.Secured, 55_000_000, 120, "Модернизация", true, false, new ConsentSet(true, true, true), ApplicationSource.Manual, SeedPersonas.FactoryPledge));
        Assert.Equal(ApplicationStatus.ManualReview, app.Status);

        Assert.Equal(ClientHistory.ManualReviewNote, EngineNote(ApplicationDto.ForClient(app)));
        Assert.Equal("Нужен взгляд аналитика", EngineNote(ApplicationDto.From(app)));
    }
}
