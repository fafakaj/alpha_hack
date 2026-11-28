using System.Text.Json;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Companies;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Domain.Scoring;
using Microsoft.Extensions.Logging;

namespace AlfaVovremya.Application.Ai;

/// <summary>
/// Подсказка агенту: что подготовить и проверить по заявке. Только объясняет — ничего не решает и не меняет.
/// Пункты собирают правила; LLM лишь переписывает их понятнее. Балл, PD, грейд и причины отказа (сведения о клиенте) на вход не попадают.
/// Доступ к клиенту проверяет <see cref="AgentDraftService.GetAsync"/>.
/// </summary>
public sealed class AgentCopilot(AgentDraftService drafts, CompanyInsightsService insights, ILlmClient llm, TimeProvider clock, ILogger<AgentCopilot> logger)
{
    private const int MaxPoints = 6;

    public async Task<AiPoints> HintAsync(AgentRef agent, string inn, Guid id, CancellationToken ct, Func<AiPoints, Task>? preview = null)
    {
        var application = await drafts.GetAsync(agent, inn, id, ct);
        var rules = await RulesAsync(application, ct);
        if (preview is not null) await preview(new AiPoints(rules, "rules", null));
        // Следующий ход, согласия и условия сделки формирует домен. Пересказ может поменять их смысл даже с теми же числами.
        if (rules.Count == 1) return new AiPoints(rules, "rules", null);
        if (await llm.IsAvailableAsync(ct))
        {
            try
            {
                var response = await llm.ChatAsync(
                [
                    LlmMessage.System("""
                        Ты помогаешь кредитному агенту подготовить заявку клиента. Перепиши пункты из JSON короче и понятнее: столько же пунктов,
                        каждый — одна строка, начинается с «- ». Первый пункт скопируй дословно.
                        Только факты из JSON, без новых цифр, советов и обещаний одобрения.
                        Решение принимает банк, подтверждает и подписывает клиент. /no_think
                        """),
                    LlmMessage.User(JsonSerializer.Serialize(rules, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })),
                ], [], ct);
                var text = LlmText.Clean(response.Content, 1200);
                var points = text
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(l => l.TrimStart('-', '•', '*', ' '))
                    .Where(l => l.Length > 0)
                    .ToList();
                var source = string.Join('\n', rules);
                // Пункты не потеряны, цифры не потеряны и не выдуманы — иначе показываем проверенные правила
                if (points.Count == rules.Count && points[0] == rules[0] && FactGuard.KeepsNumbers(source, text) && FactGuard.KeepsNumbers(text, source)
                    && points.Zip(rules).All(pair => !TrancheExplanation.Mentions(pair.First) && !TrancheExplanation.Mentions(pair.Second)
                        || TrancheExplanation.Preserves(pair.Second, pair.First)))
                    return new AiPoints(points, "llm", llm.Model);
                logger.LogWarning("Подсказка агенту не прошла проверку фактов, используем правила");
            }
            catch (Exception ex) when (ex is LlmUnavailableException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Подсказка агенту без LLM: {Error}", ex.Message);
            }
        }
        return new AiPoints(rules, "rules", null);
    }

    private async Task<IReadOnlyList<string>> RulesAsync(LoanApplication a, CancellationToken ct)
    {
        var step = NextSteps.For(a, ActorRole.Agent, clock.GetUtcNow());
        var points = new List<string> { $"{step.Title}: {step.Hint}" };
        if (TrancheExplanation.For(a) is { } explanation) points.Add(explanation);
        if (a.Status == ApplicationStatus.Draft)
        {
            var product = ProductCatalog.Get(a.Product);
            points.AddRange(await PreliminaryAsync(a, ct));
            if (a.Pledge is { } pledge)
                points.Add($"Залог: оценочная стоимость {pledge.Value:N0} ₽ — подготовьте отчёт об оценке и документы на объект");
            else if (product.Collateral == CollateralPolicy.Optional && !a.Collateral)
                points.Add("Залога нет: если у клиента есть имущество, залог может улучшить условия");
            points.Add("Согласия на БКИ, персональные данные и ФНС даёт только клиент — предупредите его");
        }
        return points.Take(MaxPoints).ToList();
    }

    /// <summary>Предварительный расчёт тем же движком, что и у клиента: мягкая проверка, в кредитной истории не отражается.</summary>
    private async Task<IReadOnlyList<string>> PreliminaryAsync(LoanApplication a, CancellationToken ct)
    {
        try
        {
            var d = await insights.SimulateAsync(a.CompanyInn, a.Request, ct);
            var points = new List<string>
            {
                d.Outcome switch
                {
                    Outcome.Approved => "Предварительный расчёт: условия проходят. Это оценка, решение принимает банк",
                    Outcome.CounterOffer => $"Предварительный расчёт: запрошено {a.Amount:N0} ₽, расчётная сумма {d.Offer?.Amount ?? d.Limit:N0} ₽. Хватит ли её для цели клиента?",
                    Outcome.ManualReview => "Предварительный расчёт: заявку будет смотреть аналитик, могут понадобиться документы",
                    // Почему — сведения о клиенте (просрочки, долги, ФССП): их видит он сам, а не агент
                    _ => "Предварительный расчёт: на таких условиях отказ вероятен — обсудите с клиентом сумму, срок или другой продукт, причины он видит в своём кабинете",
                },
            };
            if (d.NeedsStatement) points.Add("Понадобится выписка по счёту за 6 месяцев: выгрузка 1С (.txt) или CSV");
            return points;
        }
        catch (Exception ex) when (ex is ExternalSourceUnavailableException or DomainException)
        {
            return [$"Предварительный расчёт сейчас недоступен: {ex.Message}"];
        }
    }
}
