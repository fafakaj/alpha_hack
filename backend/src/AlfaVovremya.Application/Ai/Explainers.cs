using System.Text.Json;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Cashflow;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Application.Ai;

public sealed record AiText(string Text, string Mode, string? Model);

public sealed record AiPoints(IReadOnlyList<string> Points, string Mode, string? Model);

/// <summary>
/// «Объясни простыми словами»: LLM пересказывает паспорт решения. На вход — только reason codes,
/// советы и условия (без ПДн и сырого текста документов), поэтому выдумать причину ей не из чего.
/// </summary>
public sealed class DecisionExplainer(ILlmClient llm, IMemoryCache cache, AiGateMetrics metrics, ILogger<DecisionExplainer> logger)
{
    /// <summary>
    /// Объяснение — одно на состояние заявки: открытие карточки не вызывает модель каждый раз (на CPU это секунды),
    /// а изменение заявки (решение аналитика, принятие оферты) даёт новое объяснение.
    /// </summary>
    public Task<AiText> ExplainAsync(LoanApplication application, CancellationToken ct) =>
        cache.GetOrCreateAsync(("explanation", application.Id, application.UpdatedAt), entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
            return ExplainNowAsync(application, ct);
        })!;

    private async Task<AiText> ExplainNowAsync(LoanApplication application, CancellationToken ct)
    {
        var decision = application.Decision ?? throw new NotFoundException("По заявке ещё нет решения");
        var facts = JsonSerializer.Serialize(new
        {
            product = ProductCatalog.Get(application.Product).Name,
            requested = application.Amount,
            outcome = decision.Outcome.ToString(),
            offer = decision.Offer,
            factors = decision.Reasons.Where(r => r.Points != 0).Select(r => new { r.Text, effect = r.Points > 0 ? "плюс" : "минус" }),
            stopFactors = decision.StopFactors,
            advice = decision.Advice,
        }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        if (await llm.IsAvailableAsync(ct))
        {
            try
            {
                var response = await llm.ChatAsync(
                [
                    LlmMessage.System("""
                        Ты объясняешь предпринимателю решение банка по кредитной заявке. Пиши по-русски, на «вы», 3–4 коротких предложения,
                        без жаргона. Используй ТОЛЬКО факты из JSON: исход, главные факторы, советы. Не добавляй новых причин и цифр.
                        Закончи одним конкретным следующим шагом. /no_think
                        """),
                    LlmMessage.User(facts),
                ], [], ct);
                var text = LlmText.Clean(response.Content, 900);
                // Исход здесь известен, поэтому проверяем только числа: их модель могла выдумать
                var known = AnswerGate.NumbersAreKnown(text, new AnswerFacts().AddJson(JsonDocument.Parse(facts).RootElement));
                if (text.Length > 0 && known) return new AiText(text, "llm", llm.Model);
                if (!known)
                {
                    metrics.Blocked([AnswerViolation.UnknownNumber]);
                    logger.LogWarning("Объяснение LLM не прошло проверку чисел, используем шаблон");
                }
            }
            catch (Exception ex) when (ex is LlmUnavailableException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Объяснение без LLM: {Error}", ex.Message);
            }
        }
        return new AiText(Template(decision), "rules", null);
    }

    private static string Template(Decision d)
    {
        var plus = d.Reasons.Where(r => r.Points > 0).Take(2).Select(r => r.Text.ToLowerInvariant()).ToList();
        var minus = d.Reasons.Where(r => r.Points < 0).Take(2).Select(r => r.Text.ToLowerInvariant()).ToList();
        var head = d.Outcome switch
        {
            Outcome.Approved => "Банк готов дать кредит на запрошенных условиях.",
            Outcome.CounterOffer => "Банк готов дать кредит, но на меньшую сумму.",
            Outcome.ManualReview => "Заявку смотрит кредитный аналитик — сумма выше автоматического лимита.",
            _ => "Сейчас банк не может одобрить заявку.",
        };
        var why = d.StopFactors.Count > 0
            ? $" Главная причина: {d.StopFactors[0].ToLowerInvariant()}."
            : (plus.Count > 0 ? $" В вашу пользу: {string.Join(", ", plus)}." : "") + (minus.Count > 0 ? $" Мешает: {string.Join(", ", minus)}." : "");
        var next = d.Advice.FirstOrDefault();
        return head + why + (next is null ? "" : $" Что сделать: {next}");
    }
}

/// <summary>Сводка для андеррайтера: ключевые риски заявки по снимку данных. Решение остаётся за человеком.</summary>
public sealed class UnderwriterCopilot(ILlmClient llm, CashflowForecaster forecaster, TimeProvider clock, ILogger<UnderwriterCopilot> logger)
{
    public async Task<AiPoints> SummarizeAsync(LoanApplication application, CancellationToken ct)
    {
        var facts = Facts(application);
        if (await llm.IsAvailableAsync(ct))
        {
            try
            {
                var response = await llm.ChatAsync(
                [
                    LlmMessage.System("""
                        Ты помогаешь кредитному аналитику МСБ. По фактам из JSON выдели 3–5 пунктов: главные риски и что проверить.
                        Каждый пункт — одна строка, начинается с «- ». Только факты из JSON, без новых цифр. Решение не предлагай. /no_think
                        """),
                    LlmMessage.User(JsonSerializer.Serialize(facts.Data, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })),
                ], [], ct);
                var points = LlmText.Clean(response.Content, 1200)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(l => l.TrimStart('-', '•', '*', ' '))
                    .Where(l => l.Length > 0)
                    .Take(6)
                    .ToList();
                if (points.Count > 0) return new AiPoints(points, "llm", llm.Model);
            }
            catch (Exception ex) when (ex is LlmUnavailableException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Сводка без LLM: {Error}", ex.Message);
            }
        }
        return new AiPoints(facts.Rules, "rules", null);
    }

    private (object Data, List<string> Rules) Facts(LoanApplication a)
    {
        var s = a.Snapshot;
        var rules = new List<string>();
        if (s is null) return (new { status = a.Status.ToString() }, ["Данные из источников ещё не собраны"]);

        var forecast = forecaster.Build(s.Registration.Inn, s.Registration.Industry, s.Account, DateOnly.FromDateTime(clock.GetLocalNow().DateTime));
        var avg = forecast.AverageMonthlyTurnover;
        rules.Add($"Запрошено {a.Amount:N0} ₽ на {a.TermMonths} мес. — {a.Amount / Math.Max(avg, 1):0.0} среднемесячного оборота ({avg:N0} ₽)");
        if (s.Bureau.Loans.Count > 0) rules.Add($"Текущий долг {s.Bureau.TotalDebt:N0} ₽ у {s.Bureau.Loans.Count} {(s.Bureau.Loans.Count % 10 == 1 && s.Bureau.Loans.Count % 100 != 11 ? "кредитора" : "кредиторов")}, платежи {s.Bureau.MonthlyPayments:N0} ₽/мес.");
        if (s.Bureau.Overdue30Last12m > 0) rules.Add($"В БКИ {s.Bureau.Overdue30Last12m} просрочка 30+ за 12 мес. — уточнить причину");
        if (s.Flags.MassAddress) rules.Add("ФНС: адрес массовой регистрации — запросить договор аренды");
        if (a.Collateral) rules.Add("Заявлен залог — нужна оценка и проверка обременений");
        if (a.Decision is { } d)
        {
            var ru = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
            var minDscr = CreditPolicy.MinDscrFor(new LoanRequest(a.Product, a.Amount, a.TermMonths, a.Collateral, a.Umbrella));
            rules.Add($"PD по скоркарте {(d.Pd * 100).ToString("0.#", ru)}% (грейд {d.RiskClass}), DSCR {d.Dscr.ToString("0.00", ru)} при пороге {minDscr.ToString("0.00", ru)}");
            if (d.MaxAmountByDscr < a.Amount) rules.Add($"По DSCR бизнес обслужит не больше {d.MaxAmountByDscr:N0} ₽ на этот срок");
        }
        if (forecast.TurnoverVariation > 0.3) rules.Add("Сильные колебания выручки — проверить сезонность и крупных контрагентов");

        var data = new
        {
            product = ProductCatalog.Get(a.Product).Name,
            requested = a.Amount,
            termMonths = a.TermMonths,
            collateral = a.Collateral,
            company = new { s.Registration.Okved, s.Registration.Region, s.Registration.RegisteredAt, s.Registration.Employees },
            revenue = new { s.Statements.RevenueLastYear, s.Statements.RevenuePrevYear },
            averageMonthlyTurnover = Math.Round(avg),
            bureau = new { debt = s.Bureau.TotalDebt, monthlyPayments = s.Bureau.MonthlyPayments, s.Bureau.Overdue30Last12m, s.Bureau.Inquiries30d },
            flags = s.Flags,
            scoring = a.Decision is null ? null : new { a.Decision.Score, a.Decision.Pd, a.Decision.Dscr, a.Decision.MaxAmountByDscr, riskClass = a.Decision.RiskClass.ToString(), a.Decision.Limit, a.Decision.ModelVersion, factors = a.Decision.Reasons.Select(r => $"{r.Text} ({r.Points:+#;-#;0})") },
        };
        return (data, rules);
    }

}
