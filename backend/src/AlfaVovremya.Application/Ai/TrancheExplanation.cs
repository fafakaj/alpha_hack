using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Products;

namespace AlfaVovremya.Application.Ai;

internal static class TrancheExplanation
{
    public static bool Mentions(string text) =>
        new[] { "транш", "частями", "по частям", "одной суммой", "поэтапн", "несколькими платежами", "разбить выдачу", "разбивать выдачу", "сумму постепенно" }
            .Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));

    public static string? For(LoanApplication application)
    {
        if (application.TrancheAdvice is not { } recorded) return null;
        // Старые заявки хранят результат, но не флаг «вся сумма сразу».
        // Озвучиваем только результат, который воспроизводится по условиям заявки.
        var inputs = recorded.Inputs;
        var rate = inputs?.Rate ?? ProductCatalog.Get(application.Product).BaseRate;
        var date = inputs?.Date ?? DateOnly.FromDateTime(application.CreatedAt.DateTime);
        var plan = inputs is null ? application.Tranches : inputs.Plan;
        if (rate is < .01m or > 1m || plan?.Any(t => t is null || t.Amount > application.Amount) == true) return null;
        if (date > DateOnly.MaxValue.AddMonths(-Math.Max(application.TermMonths, LendingPolicy.DrawdownMonths))) return null;
        foreach (var needAllNow in inputs is null ? new[] { false, true } : new[] { inputs.NeedAllNow })
        {
            TrancheAdviceResult? result;
            try
            {
                result = TrancheAdvisor.Advise(application.Product, application.Amount, application.TermMonths,
                    rate, application.Purpose, date, plan, needAllNow);
            }
            catch (DomainException) { return null; }
            if (result is null || result.Advice != recorded.Advice || result.Benefit != recorded.Benefit) continue;
            var direction = result.Advice switch
            {
                TrancheAdvice.Parts => "получать деньги частями",
                TrancheAdvice.Single => "получить деньги одной суммой",
                _ => "оба варианта допустимы",
            };
            var comparison = result.Benefit >= 0 ? "Экономия при выдаче частями" : "Доплата при выдаче частями";
            return $"Совет по заявке A-{application.Number}: {direction}. {comparison}: {Math.Abs(result.Benefit):N2} ₽.";
        }
        return null;
    }

    public static bool Preserves(string expected, string candidate) =>
        FactGuard.KeepsNumbers(expected, candidate) && FactGuard.KeepsNumbers(candidate, expected)
        && (expected.Equals(candidate, StringComparison.Ordinal)
            || expected.StartsWith("Совет по заявке ", StringComparison.Ordinal)
                && candidate == "Рекомендация по заявке " + expected["Совет по заявке ".Length..]);
}
