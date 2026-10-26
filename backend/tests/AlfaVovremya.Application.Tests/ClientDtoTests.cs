using System.Text.Json;
using System.Text.Json.Nodes;
using AlfaVovremya.Api;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.Infrastructure;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlfaVovremya.Application.Tests;

/// <summary>
/// Клиент не видит внутреннюю оценку банка: балл, PD, класс риска (грейд) и имя сотрудника, который предложил решение.
/// Бэк-офис получает всё как есть. Проверяем по JSON — ровно то, что уходит в браузер.
/// </summary>
public class ClientDtoTests
{
    private static readonly string[] Internal = ["score", "pd", "riskClass"];

    private readonly FixedTimeProvider _clock = new();
    private readonly InMemoryApplicationRepository _repository = new();
    private readonly FakeBorrowerGateway _gateway;
    private readonly LoanApplicationService _service;
    private readonly PipelineProcessor _pipeline;

    public ClientDtoTests()
    {
        _gateway = new FakeBorrowerGateway(_clock);
        _service = new LoanApplicationService(_repository, _gateway, new DocumentPolicy(), _clock);
        _pipeline = new PipelineProcessor(_repository, _gateway, new DecisionEngine(), _clock, NullLogger<PipelineProcessor>.Instance);
    }

    [Fact]
    public async Task Client_application_hides_model_internals_and_employee_backoffice_sees_them()
    {
        var app = await PendingSecondSignatureAsync();

        var client = Serialize(ApplicationDto.ForClient(app));
        var bank = Serialize(ApplicationDto.From(app));

        AssertNoInternals(client["decision"]!);
        foreach (var alternative in client["decision"]!["alternatives"]?.AsArray() ?? [])
            AssertNoInternals(alternative!);
        Assert.Equal("хорошая", client["decision"]!["reliability"]!.GetValue<string>());
        Assert.NotNull(client["pendingDecision"]);
        Assert.Null(client["pendingDecision"]!["proposedBy"]);
        Assert.Null(client["pendingDecision"]!["comment"]);

        foreach (var field in Internal) Assert.NotNull(bank["decision"]![field]);
        Assert.Equal("Андеррайтер Е. Волкова", bank["pendingDecision"]!["proposedBy"]!.GetValue<string>());
    }

    [Fact]
    public async Task Simulator_and_radar_answer_without_model_internals()
    {
        var insights = new CompanyInsightsService(_gateway, new CashflowForecaster(), new DecisionEngine(), _clock);
        var decision = await insights.SimulateAsync(SeedPersonas.Get("logistics").Inn, new LoanRequest(ProductCode.Growth, 8_000_000, 36, false, false), CancellationToken.None);

        var simulation = Serialize(DecisionDto.ForClient(decision));

        AssertNoInternals(simulation);
        Assert.NotNull(simulation["offer"]);
        var cashflow = Serialize(CashflowDto.From(await insights.GetCashflowAsync(SeedPersonas.Get("coffee").Inn, CancellationToken.None)));
        AssertNoInternals(cashflow["radarOffer"]!["decision"]!);
    }

    private async Task<LoanApplication> PendingSecondSignatureAsync()
    {
        var app = await _service.SubmitAsync(
            SeedPersonas.Get("factory").Inn,
            new SubmitApplicationCommand(ProductCode.Secured, 55_000_000, 120, "Модернизация", true, false, new ConsentSet(true, true, true), ApplicationSource.Manual, SeedPersonas.FactoryPledge),
            "Клиент", null, CancellationToken.None);
        for (var i = 0; i < 10 && await _pipeline.AdvanceAsync(app.Id, CancellationToken.None) is StepResult.Advanced; i++)
        {
        }
        await _service.DecideAsync(app.Id, UnderwriterVerdict.Approve, "Андеррайтер Е. Волкова", "Залог ликвидный", CancellationToken.None);
        Assert.NotNull(app.PendingDecision);
        return app;
    }

    private static void AssertNoInternals(JsonNode node)
    {
        foreach (var field in Internal)
            Assert.False(node.AsObject().ContainsKey(field), $"клиенту ушло поле {field}: {node.ToJsonString()}");
    }

    private static JsonNode Serialize<T>(T value) => JsonNode.Parse(JsonSerializer.Serialize(value, Json.Options))!;
}
