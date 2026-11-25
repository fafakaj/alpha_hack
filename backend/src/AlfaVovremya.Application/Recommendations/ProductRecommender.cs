using AlfaVovremya.Application.Applications;
using AlfaVovremya.Application.Lending;
using System.Globalization;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;

namespace AlfaVovremya.Application.Recommendations;

/// <summary>Что клиент написал или выбрал. Явные поля важнее разобранного текста.</summary>
public sealed record NeedRequest(string? Text, LoanPurpose? Purpose, decimal? Amount, int? TermMonths, bool? Collateral);

/// <summary>Продукт в выдаче: итоговая оценка = P(одобрения) × ценность для клиента, плюс объяснение «почему».</summary>
public sealed record ProductRecommendation(
    ProductCode Product,
    string Name,
    bool Eligible,
    double Score,
    double ApprovalChance,
    double ClientValue,
    Outcome? Outcome,
    Offer? Offer,
    IReadOnlyList<string> Why,
    IReadOnlyList<string> WhyNot);

public sealed record RecommendationWeights(double Fit, double Cost, double Speed, double NoCollateral);

public sealed record RecommendationResult(
    ParsedNeed Need,
    IReadOnlyList<ProductRecommendation> Products,
    string? NothingFits,
    RecommendationWeights Weights);

/// <summary>
/// Рекомендатор (research/02 §B.2): жёсткие правила допустимости → для допустимых продуктов движок решений даёт
/// шанс одобрения → ранжирование по P(одобрения) × U(клиент) с весами, которые видно в ответе → честное
/// «ничего не подходит». Коллаборативная фильтрация не нужна: истории «клиент — продукт» нет (холодный старт).
/// </summary>
public sealed class ProductRecommender(
    NeedParser parser,
    IBorrowerDataGateway gateway,
    DecisionEngine engine,
    TimeProvider clock,
    ILoanApplicationRepository? applications = null,
    CashflowForecaster? forecaster = null,
    ILoanRepository? loans = null)
{
    private readonly CashflowForecaster _forecaster = forecaster ?? new CashflowForecaster();

    public static RecommendationWeights Weights { get; } = new(Fit: 0.4, Cost: 0.3, Speed: 0.2, NoCollateral: 0.1);

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>Цель → продукты: первый — основной (соответствие 1,0), остальные — запасные (0,7).</summary>
    private static readonly Dictionary<LoanPurpose, ProductCode[]> ByPurpose = new()
    {
        [LoanPurpose.CashGap] = [ProductCode.Overdraft],
        [LoanPurpose.Inventory] = [ProductCode.Express, ProductCode.Overdraft],
        [LoanPurpose.Equipment] = [ProductCode.Express, ProductCode.Growth, ProductCode.Secured],
        [LoanPurpose.NewLocation] = [ProductCode.Growth, ProductCode.Express],
        [LoanPurpose.Vehicle] = [ProductCode.Growth, ProductCode.Secured],
        [LoanPurpose.RealEstate] = [ProductCode.Secured, ProductCode.Growth],
        [LoanPurpose.Refinance] = [ProductCode.Growth, ProductCode.Express],
        [LoanPurpose.Tender] = [],
    };

    private static readonly Dictionary<ProductCode, double> Speed = new()
    {
        [ProductCode.Overdraft] = 1.0,
        [ProductCode.Express] = 0.9,
        [ProductCode.Growth] = 0.6,
        [ProductCode.Secured] = 0.2,
    };

    private static readonly Dictionary<ProductCode, int> DefaultTerm = new()
    {
        [ProductCode.Overdraft] = 12,
        [ProductCode.Express] = 24,
        [ProductCode.Growth] = 36,
        [ProductCode.Secured] = 84,
    };

    public async Task<RecommendationResult> RecommendAsync(string inn, NeedRequest request, CancellationToken ct)
    {
        var parsed = string.IsNullOrWhiteSpace(request.Text)
            ? new ParsedNeed(null, null, null, null, null, 0, [], "form")
            : await parser.ParseAsync(request.Text, ct);
        var need = parsed with
        {
            Purpose = request.Purpose ?? parsed.Purpose,
            Amount = request.Amount ?? parsed.Amount,
            TermMonths = request.TermMonths ?? parsed.TermMonths,
            Collateral = request.Collateral ?? parsed.Collateral,
        };

        var registration = await gateway.FindRegistrationAsync(new Inn(inn).Value, ct) ?? throw new NotFoundException($"Компания с ИНН {inn} не найдена");
        var snapshot = await gateway.CollectAsync(registration.Inn, BureauRequestKind.Soft, ct);
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

        var exposures = applications is null ? [] : await OwnExposures.LoadAsync(applications, registration.Inn, null, clock.GetUtcNow(), ct, loans);
        // «Не хватает на зарплату» без суммы — берём сумму радара: худшую точку прогноза с запасом, как в ленте
        if (need is { Purpose: LoanPurpose.CashGap, Amount: null }
            && _forecaster.Build(registration.Inn, registration.Industry, snapshot.Account, today).Gap is { Structural: false } gap)
            need = need with { Amount = gap.SuggestedLimit, AmountSource = "radar" };
        var items = ProductCatalog.All.Select(p => Evaluate(p, need, snapshot, today, exposures)).ToList();
        var ranked = items
            .OrderByDescending(i => i.Score)
            .ThenByDescending(i => i.Eligible)
            .ToList();
        return new RecommendationResult(need, ranked, NothingFits(need, ranked), Weights);
    }

    private ProductRecommendation Evaluate(CreditProduct product, ParsedNeed need, Domain.Borrowers.EnrichmentSnapshot snapshot, DateOnly today, IReadOnlyList<BankExposure> exposures)
    {
        var whyNot = new List<string>();
        var fit = Fit(product.Code, need.Purpose);
        if (fit == 0) whyNot.Add(need.Purpose == LoanPurpose.Tender
            ? "Для госзакупок нужна банковская гарантия, а не кредит: оплата участия в тендере — запрещённая цель кредита"
            : $"Не для цели «{NeedParser.Title(need.Purpose!.Value)}»");
        if (need.Amount is { } a && a > product.MaxAmount) whyNot.Add($"Максимум по продукту — {Money(product.MaxAmount)}");
        if (need.Amount is { } b && b < product.MinAmount) whyNot.Add($"Минимум по продукту — {Money(product.MinAmount)}");
        if (product.Collateral == CollateralPolicy.Required && need.Collateral != true) whyNot.Add("Нужен залог недвижимости или оборудования");

        if (whyNot.Count > 0)
            return new ProductRecommendation(product.Code, product.Name, false, 0, 0, 0, null, null, [], whyNot);

        var term = Math.Clamp(need.TermMonths ?? DefaultTerm[product.Code], product.MinTerm, product.MaxTerm);
        var amount = need.Amount ?? product.MinAmount;
        var decision = engine.Decide(snapshot, new LoanRequest(product.Code, amount, term, need.Collateral == true, false), today, exposures);

        var chance = ApprovalChance(product, decision, amount);
        var rate = (double)(decision.Offer?.Rate ?? product.BaseRate);
        var cost = 1 - Math.Clamp((rate - 0.15) / 0.15, 0, 1);
        var noCollateral = product.Collateral switch
        {
            CollateralPolicy.None => 1.0,
            CollateralPolicy.Optional => 0.7,
            _ => 0.0,
        };
        var value = Weights.Fit * fit + Weights.Cost * cost + Weights.Speed * Speed[product.Code] + Weights.NoCollateral * noCollateral;

        // Сначала причина отказа, потом что с ней делать: первая строка стоит у недоступной кнопки (J5)
        IReadOnlyList<string> refusal = decision.StopFactors.Count > 0 ? decision.StopFactors : ["Сейчас банк не одобрит: риск выше политики продукта"];
        var why = new List<string>();
        if (need.Purpose is { } purpose && fit >= 1) why.Add($"Основной продукт для цели «{NeedParser.Title(purpose)}»");
        else if (need.Purpose is { } other && fit > 0.5) why.Add($"Подходит и для цели «{NeedParser.Title(other)}»");
        why.Add(decision.Outcome switch
        {
            Outcome.Approved when need.Amount is null => $"Предварительно одобряем — до {Money(decision.Limit)}",
            Outcome.Approved => $"Предварительно одобряем {Money(amount)} на {term} мес.",
            Outcome.ManualReview => "Решение примет кредитный аналитик",
            Outcome.CounterOffer => $"На других условиях: {Money(decision.Offer!.Amount)} на {decision.Offer.TermMonths} мес.",
            _ => refusal[0],
        });
        why.Add($"Ставка от {(rate * 100).ToString("0.#", Ru)}%, решение {product.DecisionTime}");
        if (product.Collateral == CollateralPolicy.None) why.Add("Без залога");
        if (!snapshot.Account.HasStatements && decision.Outcome != Outcome.Rejected) why.Add("Понадобится выписка из вашего банка за 6 месяцев");

        return new ProductRecommendation(
            product.Code,
            product.Name,
            decision.Outcome != Outcome.Rejected,
            Math.Round(chance * value, 3),
            chance,
            Math.Round(value, 3),
            decision.Outcome,
            decision.Offer,
            why,
            decision.Outcome == Outcome.Rejected ? refusal.Concat(decision.Advice).Take(2).ToList() : []);
    }

    /// <summary>
    /// Шанс получить нужные деньги — из того же паспорта решения, а не из таблицы исходов: доля суммы, которую банк
    /// готов дать (контроферта — меньше 1), × запас до порога PD продукта (чем ближе PD к порогу, тем вероятнее,
    /// что полный запрос в БКИ и проверки заявки изменят исход) × 0,7, если решение за аналитиком.
    /// Эвристика до появления истории выдач: тогда её заменит доля одобрений по похожим заявкам.
    /// </summary>
    public static double ApprovalChance(CreditProduct product, Decision decision, decimal requested)
    {
        if (decision.Outcome == Outcome.Rejected || decision.Offer is null || requested <= 0) return 0;
        var coverage = Math.Min(1, (double)(decision.Offer.Amount / requested));
        var pdHeadroom = Math.Clamp(1 - decision.Pd / product.MaxPdManual, 0, 1);
        var reliability = 0.6 + 0.4 * Math.Sqrt(pdHeadroom);
        var analyst = decision.Outcome == Outcome.ManualReview ? 0.7 : 1;
        return Math.Round(coverage * reliability * analyst, 3);
    }

    private static double Fit(ProductCode product, LoanPurpose? purpose)
    {
        if (purpose is null or LoanPurpose.Other) return 0.5;
        var list = ByPurpose[purpose.Value];
        var index = Array.IndexOf(list, product);
        return index switch
        {
            < 0 => 0,
            0 => 1.0,
            _ => 0.7,
        };
    }

    private static string? NothingFits(ParsedNeed need, IReadOnlyList<ProductRecommendation> items)
    {
        if (items.Any(i => i.Eligible)) return null;
        if (need.Purpose == LoanPurpose.Tender)
            return "Кредит на участие в тендере не выдаётся. Подойдёт банковская гарантия по 44-ФЗ/223-ФЗ — оформим её отдельно.";
        var advice = items.SelectMany(i => i.WhyNot).FirstOrDefault(w => w.StartsWith("Вернитесь", StringComparison.Ordinal));
        return advice is null
            ? "Сейчас ни один кредит не подходит под эту задачу. Измените сумму или срок — или напишите, что именно нужно, менеджер подберёт решение."
            : $"Сейчас ни один кредит не подходит. {advice}";
    }

    private static string Money(decimal value) => value >= 1_000_000
        ? (value / 1_000_000).ToString("0.##", Ru) + " млн ₽"
        : (value / 1_000).ToString("0", Ru) + " тыс. ₽";
}
