using AlfaVovremya.Application.Applications;
using System.Globalization;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Cashflow;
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
    double? Pd,
    IReadOnlyList<string> Why,
    IReadOnlyList<string> WhyNot);

public sealed record RecommendationWeights(double Fit, double Cost, double Speed, double NoCollateral);

/// <param name="Hint">Небанковская или смежная альтернатива, которую стоит сравнить (лизинг для транспорта и оборудования).</param>
public sealed record RecommendationResult(
    ParsedNeed Need,
    IReadOnlyList<ProductRecommendation> Products,
    string? NothingFits,
    RecommendationWeights Weights,
    string? Hint = null);

/// <summary>
/// Рекомендатор (research/02 §B.2): жёсткие правила допустимости → для допустимых продуктов движок решений даёт
/// шанс одобрения → ранжирование по P(одобрения) × U(клиент) с весами, которые видно в ответе → честное
/// «ничего не подходит». Коллаборативная фильтрация не нужна: истории «клиент — продукт» нет (холодный старт).
/// Шанс одобрения: автоодобрение — 1 (или 0,85, пока не подтверждены обороты); ручная проверка — доля одобрений
/// аналитиков по истории заявок (байесовское сглаживание к 0,6); контрпредложение — доля запрошенной суммы,
/// которую банк готов дать.
/// </summary>
public sealed class ProductRecommender(
    NeedParser parser,
    IBorrowerDataGateway gateway,
    DecisionEngine engine,
    CashflowForecaster forecaster,
    TimeProvider clock,
    ILoanApplicationRepository? applications = null)
{
    /// <summary>Априорная доля одобрений аналитиком и «вес» априори в заявках — пока своей истории мало.</summary>
    private const double PriorManualApproval = 0.6, PriorWeight = 10;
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

        // Кассовый разрыв без суммы — берём сумму, которую видит радар, а не минимум продукта
        var radarAmount = (decimal?)null;
        if (need.Purpose == LoanPurpose.CashGap && need.Amount is null
            && forecaster.Build(registration.Inn, registration.Industry, snapshot.Account, today).Gap is { Structural: false } gap)
            radarAmount = gap.SuggestedLimit;

        var exposures = applications is null ? [] : await OwnExposures.LoadAsync(applications, registration.Inn, null, ct);
        var manualApproval = await ManualApprovalRateAsync(ct);
        var items = ProductCatalog.All.Select(p => Evaluate(p, need, snapshot, today, exposures, radarAmount, manualApproval)).ToList();
        var ranked = items
            .OrderByDescending(i => i.Score)
            .ThenByDescending(i => i.Eligible)
            .ToList();
        var hint = need.Purpose is LoanPurpose.Vehicle or LoanPurpose.Equipment
            ? "Для транспорта и оборудования сравните с лизингом (Альфа-Лизинг): аванс от 10%, имущество само служит обеспечением, НДС по платежам — к вычету. Кредит выгоднее, если техника нужна в собственность сразу."
            : null;
        return new RecommendationResult(need, ranked, NothingFits(need, ranked), Weights, hint);
    }

    /// <summary>Доля одобрений аналитиков (одобрено или контроферта) среди ручных решений, сглаженная к априорной.</summary>
    private async Task<double> ManualApprovalRateAsync(CancellationToken ct)
    {
        if (applications is null) return PriorManualApproval;
        var decided = (await applications.ListAsync(null, 500, ct))
            .Where(a => a.Decision?.DecidedBy == DecisionMaker.Underwriter && a.Decision.Outcome != Outcome.ManualReview)
            .ToList();
        var approved = decided.Count(a => a.Decision!.Outcome is Outcome.Approved or Outcome.CounterOffer);
        return (approved + PriorManualApproval * PriorWeight) / (decided.Count + PriorWeight);
    }

    private ProductRecommendation Evaluate(
        CreditProduct product, ParsedNeed need, Domain.Borrowers.EnrichmentSnapshot snapshot, DateOnly today, IReadOnlyList<BankExposure> exposures,
        decimal? radarAmount, double manualApproval)
    {
        var whyNot = new List<string>();
        var fit = Fit(product.Code, need.Purpose);
        if (fit == 0) whyNot.Add(need.Purpose == LoanPurpose.Tender
            ? "Для госзакупок нужна банковская гарантия, а не кредит: оплата участия в тендере — запрещённая цель кредита"
            : $"Не для цели «{NeedParser.Title(need.Purpose!.Value)}»");
        if (need.Amount is { } a && a > product.MaxAmount) whyNot.Add($"Максимум по продукту — {Money(product.MaxAmount)}");
        if (need.Amount is { } b && b < product.MinAmount) whyNot.Add($"Минимум по продукту — {Money(product.MinAmount)}");
        if (product.Collateral == CollateralPolicy.Required && need.Collateral != true) whyNot.Add("Нужен залог недвижимости или оборудования");
        if (product.Code == ProductCode.Overdraft && exposures.Any(e => e.Product == ProductCode.Overdraft)) whyNot.Add("Овердрафт у вас уже есть — второй лимит не выдаём");

        if (whyNot.Count > 0)
            return new ProductRecommendation(product.Code, product.Name, false, 0, 0, 0, null, null, null, [], whyNot);

        var term = Math.Clamp(need.TermMonths ?? DefaultTerm[product.Code], product.MinTerm, product.MaxTerm);
        var amount = Math.Clamp(need.Amount ?? (product.Code == ProductCode.Overdraft ? radarAmount : null) ?? product.MinAmount, product.MinAmount, product.MaxAmount);
        var pledged = need.Collateral == true || product.Collateral == CollateralPolicy.Required;
        // Стоимость залога в подборе не спрашиваем: предварительно считаем, что залога хватает по LTV, — оценку уточнит аналитик
        var collateralValue = pledged ? Math.Ceiling(amount / CreditPolicy.Config.Collateral.MaxLtv) : (decimal?)null;
        var decision = engine.Decide(snapshot, new LoanRequest(product.Code, amount, term, pledged, false, collateralValue), today, exposures);

        var chance = decision.Outcome switch
        {
            Outcome.Approved => snapshot.Account.HasStatements ? 1.0 : 0.85,
            Outcome.ManualReview => Math.Round(manualApproval, 2),
            Outcome.CounterOffer when decision.Offer is { } o => Math.Round((double)(o.Amount / amount), 2),
            _ => 0.0,
        };
        var rate = (double)(decision.Offer?.Rate ?? product.BaseRate);
        var cost = 1 - Math.Clamp((rate - 0.15) / 0.15, 0, 1);
        var noCollateral = product.Collateral switch
        {
            CollateralPolicy.None => 1.0,
            CollateralPolicy.Optional => 0.7,
            _ => 0.0,
        };
        var value = Weights.Fit * fit + Weights.Cost * cost + Weights.Speed * Speed[product.Code] + Weights.NoCollateral * noCollateral;

        var why = new List<string>();
        if (need.Purpose is { } purpose && fit >= 1) why.Add($"Основной продукт для цели «{NeedParser.Title(purpose)}»");
        else if (need.Purpose is { } other && fit > 0.5) why.Add($"Подходит и для цели «{NeedParser.Title(other)}»");
        why.Add(decision.Outcome switch
        {
            Outcome.Approved when need.Amount is null && radarAmount is not null && product.Code == ProductCode.Overdraft => $"Закроет прогнозный разрыв: {Money(amount)}",
            Outcome.Approved when need.Amount is null => $"Предварительно одобряем — до {Money(decision.Limit)}",
            Outcome.Approved => $"Предварительно одобряем {Money(amount)} на {term} мес.",
            Outcome.ManualReview => $"Решение примет кредитный аналитик — обычно одобряют {chance:P0} таких заявок",
            Outcome.CounterOffer => $"На других условиях: {Money(decision.Offer!.Amount)} на {decision.Offer.TermMonths} мес.",
            _ => decision.StopFactors.FirstOrDefault() ?? "Сейчас банк не одобрит: риск выше политики продукта",
        });
        why.Add($"Ставка от {(rate * 100).ToString("0.#", Ru)}%, решение {product.DecisionTime}");
        if (product.Collateral == CollateralPolicy.None) why.Add("Без залога");

        return new ProductRecommendation(
            product.Code,
            product.Name,
            decision.Outcome != Outcome.Rejected,
            Math.Round(chance * value, 3),
            chance,
            Math.Round(value, 3),
            decision.Outcome,
            decision.Offer,
            decision.Pd,
            why,
            decision.Outcome == Outcome.Rejected ? decision.StopFactors.Concat(decision.Advice).Take(2).ToList() : []);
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
