using System.Text.Json;
using AlfaVovremya.Application.Ai;
using AlfaVovremya.Application.Recommendations;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using AlfaVovremya.TestKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlfaVovremya.Application.Tests;

/// <summary>Подставная LLM для structured outputs: отдаёт заданный JSON и запоминает схему.</summary>
internal sealed class JsonLlm(string json) : ILlmClient
{
    public JsonElement? LastSchema { get; private set; }
    public string? Model => "json";

    public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);

    public Task<LlmResponse> ChatAsync(IReadOnlyList<LlmMessage> messages, IReadOnlyList<LlmToolDefinition> tools, CancellationToken ct) =>
        throw new InvalidOperationException("Для разбора запроса нужен ответ по схеме");

    public Task<string> CompleteJsonAsync(IReadOnlyList<LlmMessage> messages, JsonElement schema, CancellationToken ct)
    {
        LastSchema = schema;
        return Task.FromResult(json);
    }
}

public class NeedParserTests
{
    [Theory]
    [InlineData("Нужно 2 млн на закупку товара на 6 месяцев", LoanPurpose.Inventory, 2_000_000, 6)]
    [InlineData("1 500 000 ₽ на ремонт и новую кофемашину", LoanPurpose.Equipment, 1_500_000, null)]
    [InlineData("не хватает на зарплату 450 тыс", LoanPurpose.CashGap, 450_000, null)]
    [InlineData("хочу купить тягач за 12 млн на 3 года", LoanPurpose.Vehicle, 12_000_000, 36)]
    [InlineData("Обеспечение контракта по 44-ФЗ", LoanPurpose.Tender, null, null)]
    [InlineData("вторая кофейня, 1,5 млн на пару лет", LoanPurpose.NewLocation, 1_500_000, 24)]
    [InlineData("Хотим вторую кофейню, нужно полтора миллиона на пару лет", LoanPurpose.NewLocation, 1_500_000, 24)]
    [InlineData("нужен миллион на закупку товара", LoanPurpose.Inventory, 1_000_000, null)]
    [InlineData("не хватает пятьсот тысяч на зарплату", LoanPurpose.CashGap, 500_000, null)]
    [InlineData("полмиллиона на новое оборудование на год", LoanPurpose.Equipment, 500_000, 12)]
    public void Rules_extract_purpose_amount_and_term(string text, LoanPurpose purpose, int? amount, int? term)
    {
        var need = NeedParser.ParseWithRules(text);
        Assert.Equal(purpose, need.Purpose);
        Assert.Equal(amount, (int?)need.Amount);
        Assert.Equal(term, need.TermMonths);
        Assert.Equal("rules", need.Source);
    }

    [Fact]
    public void Amount_is_not_mistaken_for_term()
    {
        var need = NeedParser.ParseWithRules("нужно на 3 млн для склада");
        Assert.Equal(3_000_000, need.Amount);
        Assert.Null(need.TermMonths);
        Assert.Contains("срок", need.Missing);
    }

    [Fact]
    public async Task Llm_fills_what_rules_missed_but_cannot_override_numbers_from_text()
    {
        // Модель «услышала» 20 млн вместо 2 млн и поняла цель словами — сумма из текста важнее
        var llm = new JsonLlm("""{"purpose":"NEW_LOCATION","amount_rub":20000000,"term_months":24,"collateral":null,"urgency_days":null}""");
        var parser = new NeedParser(llm, NullLogger<NeedParser>.Instance);

        var need = await parser.ParseAsync("Хотим вторую кофейню у метро, нужно 2 млн", CancellationToken.None);

        Assert.Equal("llm", need.Source);
        Assert.Equal(LoanPurpose.NewLocation, need.Purpose);
        Assert.Equal(2_000_000, need.Amount);
        Assert.Equal(24, need.TermMonths);
        Assert.NotNull(llm.LastSchema);
    }

    [Fact]
    public async Task Broken_llm_json_falls_back_to_rules()
    {
        var parser = new NeedParser(new JsonLlm("это не json"), NullLogger<NeedParser>.Instance);
        var need = await parser.ParseAsync("закупка товара на 800 тыс", CancellationToken.None);
        Assert.Equal("rules", need.Source);
        Assert.Equal(LoanPurpose.Inventory, need.Purpose);
        Assert.Equal(800_000, need.Amount);
    }
}

public class RecommenderTests
{
    private readonly FixedTimeProvider _clock = new();
    private readonly ProductRecommender _recommender;

    public RecommenderTests()
    {
        _recommender = new ProductRecommender(
            new NeedParser(new DisabledLlmClient(), NullLogger<NeedParser>.Instance),
            new FakeBorrowerGateway(_clock),
            new DecisionEngine(),
            _clock);
    }

    private static string Inn(string persona) => SeedPersonas.Get(persona).Inn;

    [Fact]
    public async Task Cash_gap_puts_overdraft_first_with_explanation()
    {
        var result = await _recommender.RecommendAsync(Inn("coffee"), new NeedRequest("не хватает 400 тыс на зарплату", null, null, null, null), CancellationToken.None);

        var top = result.Products[0];
        Assert.Equal(ProductCode.Overdraft, top.Product);
        Assert.True(top.Eligible);
        Assert.Equal(Outcome.Approved, top.Outcome);
        Assert.Contains(top.Why, w => w.Contains("кассовый разрыв"));
        Assert.Null(result.NothingFits);
        // Ранжирование по P(одобрения) × ценность
        Assert.Equal(result.Products.Select(p => p.Score).OrderByDescending(s => s), result.Products.Select(p => p.Score));
    }

    [Fact]
    public async Task Cash_gap_without_amount_takes_the_radar_amount_not_the_product_minimum()
    {
        var result = await _recommender.RecommendAsync(Inn("coffee"), new NeedRequest("не хватает денег на зарплату", null, null, null, null), CancellationToken.None);

        Assert.Equal("radar", result.Need.AmountSource);
        Assert.True(result.Need.Amount > ProductCatalog.Get(ProductCode.Overdraft).MinAmount);
        Assert.Equal(result.Need.Amount, result.Products[0].Offer!.Amount);
    }

    [Fact]
    public void Approval_chance_depends_on_the_decision_not_on_a_fixed_table()
    {
        var express = ProductCatalog.Get(ProductCode.Express);
        Decision With(Outcome outcome, double pd, decimal offered) =>
            new(outcome, 600, RiskClass.A, [], [], offered, DecisionEngine.MakeOffer(express, offered, 24, 0.225m), [], CreditPolicy.Version, DecisionMaker.Auto, pd);

        var safe = ProductRecommender.ApprovalChance(express, With(Outcome.Approved, 0.01, 1_000_000), 1_000_000);
        var edge = ProductRecommender.ApprovalChance(express, With(Outcome.Approved, 0.09, 1_000_000), 1_000_000);
        var half = ProductRecommender.ApprovalChance(express, With(Outcome.CounterOffer, 0.01, 500_000), 1_000_000);
        var manual = ProductRecommender.ApprovalChance(express, With(Outcome.ManualReview, 0.01, 1_000_000), 1_000_000);

        Assert.True(safe > edge, "ближе к порогу PD — ниже шанс");
        Assert.Equal(safe / 2, half, 2);
        Assert.True(manual < safe);
        Assert.InRange(safe, 0.9, 1.0);
    }

    /// <summary>J5: у недоступной кнопки стоит причина отказа, а не совет «подтвердите адрес».</summary>
    [Fact]
    public async Task J5_rejected_product_names_the_refusal_before_advice()
    {
        // С 24 ноября «Стройке» уже полгода: стоп-фактора по возрасту нет, отказ — по риску
        _clock.Now = new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.FromHours(3));
        var result = await _recommender.RecommendAsync(Inn("construction"), new NeedRequest(null, LoanPurpose.CashGap, null, null, null), CancellationToken.None);

        var overdraft = result.Products.Single(p => p.Product == ProductCode.Overdraft);
        Assert.False(overdraft.Eligible);
        Assert.Equal("Сейчас банк не одобрит: риск выше политики продукта", overdraft.WhyNot[0]);
    }

    [Fact]
    public async Task Ineligible_products_explain_why_not()
    {
        var result = await _recommender.RecommendAsync(Inn("factory"), new NeedRequest(null, LoanPurpose.RealEstate, 60_000_000, 84, null), CancellationToken.None);

        var secured = result.Products.Single(p => p.Product == ProductCode.Secured);
        Assert.False(secured.Eligible);
        Assert.Contains(secured.WhyNot, w => w.Contains("залог"));
        var express = result.Products.Single(p => p.Product == ProductCode.Express);
        Assert.Contains(express.WhyNot, w => w.Contains("Максимум"));
    }

    [Fact]
    public async Task Tender_gets_honest_nothing_fits_with_guarantee_hint()
    {
        var result = await _recommender.RecommendAsync(Inn("construction"), new NeedRequest("нужно обеспечение заявки на тендер", null, null, null, null), CancellationToken.None);

        Assert.All(result.Products, p => Assert.False(p.Eligible));
        Assert.Contains("гарантия", result.NothingFits);
    }

    [Fact]
    public async Task Young_business_gets_plan_instead_of_empty_list()
    {
        var result = await _recommender.RecommendAsync(Inn("construction"), new NeedRequest(null, LoanPurpose.Equipment, 3_000_000, 24, null), CancellationToken.None);

        Assert.DoesNotContain(result.Products, p => p.Eligible);
        Assert.Contains("Вернитесь", result.NothingFits);
    }
}
