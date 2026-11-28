using AlfaVovremya.Application.Ai;
using AlfaVovremya.Application.Recommendations;
using AlfaVovremya.Infrastructure.Ai;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Application.Tests;

// Короткие фрагменты опубликованных запросов. Первичные ссылки и граница среза — в research/06-real-case-validation.md.
public class PublishedNeedTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("4 млн рублей на открытие второго хостела тоже в арендованном помещении", LoanPurpose.NewLocation, 4_000_000)]
    [InlineData("5 млн ₽ мы хотели взять в кредит, чтобы купить подержанную фуру и прицеп", LoanPurpose.Vehicle, 5_000_000)]
    [InlineData("6 млн на закупку новой коллекции", LoanPurpose.Inventory, 6_000_000)]
    public async Task Parse_the_borrowers_purpose_without_the_outcome(string text, LoanPurpose purpose, int rubles)
    {
        var modelUrl = Environment.GetEnvironmentVariable("PUBLISHED_CASE_OLLAMA_URL");
        using var http = new HttpClient();
        ILlmClient llm = new DisabledLlmClient();
        if (!string.IsNullOrWhiteSpace(modelUrl))
        {
            http.BaseAddress = new Uri(modelUrl);
            llm = new OllamaLlmClient(http, Options.Create(new AiOptions()), TimeProvider.System, NullLogger<OllamaLlmClient>.Instance);
        }
        var parser = new NeedParser(llm, NullLogger<NeedParser>.Instance);
        var need = await parser.ParseAsync(text, CancellationToken.None);
        output.WriteLine($"{need.Source}: цель {need.Purpose}, сумма {need.Amount}, срок {need.TermMonths?.ToString() ?? "не указан"}");
        Assert.Equal(string.IsNullOrWhiteSpace(modelUrl) ? "rules" : "llm", need.Source);
        Assert.Equal(purpose, need.Purpose);
        Assert.Equal(rubles, need.Amount);
        Assert.Null(need.TermMonths);
        Assert.Null(need.Collateral);
    }
}
