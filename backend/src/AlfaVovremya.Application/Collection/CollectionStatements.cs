using System.Globalization;
using System.Text.RegularExpressions;

namespace AlfaVovremya.Application.Collection;

/// <summary>Утвердительные реплики учебного сбора. Для неоднозначной фразы остаётся форма уточнения.</summary>
internal static partial class CollectionStatements
{
    [GeneratedRegex(@"\b(?:срок\w*|месяц\w*|полгода|пол(?:утора|тора)\s+год\w*|год(?:а|ов|ах)?|лет)\b", Options)]
    private static partial Regex Duration();
    [GeneratedRegex(@"\b(?:поставк\w*|договор\w*|доставк\w*|гаранти\w*|изготовлени\w*)\b", Options)]
    private static partial Regex DocumentDuration();
    [GeneratedRegex(@"\b(?:кредит\w*|за[её]м\w*|займ\w*|ссуд\w*)\b", Options)]
    private static partial Regex CreditReference();
    internal static bool MentionsCreditDuration(string text) =>
        text.Split(['.', '!', '?', ';', ',', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Any(clause => Duration().IsMatch(clause) && (!DocumentDuration().IsMatch(clause) ||
                CreditReference().IsMatch(clause)));

    private const string Amount = @"(?<sum>[0-9]{1,9}(?:[,.][0-9]{1,2})?)\s*(?<unit>миллион(?:а|ов)?|млн|тысяч(?:а|и)?|тыс|рублей|рубля|рубль|руб|₽)";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    [GeneratedRegex(@"^\s*(?:нужны?|просим|прошу)\s+" + Amount + @"\s+на (?:покупку )?стан(?:ок|ка)(?:\s+СТ-4)?[.!]?\s*(?:(?:сч[её]т прикрепил[аи]?,?\s*)?(?<promise>договор завтра пришл[юе]м?|договор завтра пришлём))?[.!]?\s*$", Options)]
    private static partial Regex Loan();

    [GeneratedRegex(@"^\s*(?:на\s+(?<months>[1-9][0-9]{0,2})\s+месяц(?:а|ев)?\s*[,;.]\s*)?" + Amount + @"\s+(?:добавим сами|добавлю сам[а]?|внес[её]м собственными средствами)[.!]?\s*$", Options)]
    private static partial Regex OwnFunds();

    internal static CollectionInput Read(string? text, DateTimeOffset at)
    {
        var empty = new CollectionInput(text, null, null, null, null);
        if (text is not { Length: > 0 and <= 4000 }) return empty;
        var loan = Loan().Match(text);
        if (loan.Success)
        {
            var tomorrow = DateOnly.FromDateTime(at.ToOffset(TimeSpan.FromHours(3)).DateTime).AddDays(1);
            return empty with { RequestedAmount = Rubles(loan), PromiseContractOn = loan.Groups["promise"].Success ? tomorrow : null };
        }
        var own = OwnFunds().Match(text);
        if (!own.Success) return empty;
        return empty with {
            ContributionAmount = Rubles(own),
            TermMonths = own.Groups["months"].Success ? int.Parse(own.Groups["months"].Value, CultureInfo.InvariantCulture) : null
        };
    }

    private static decimal Rubles(Match match)
    {
        var amount = decimal.Parse(match.Groups["sum"].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        var unit = match.Groups["unit"].Value.ToLowerInvariant();
        return amount * (unit.StartsWith("м", StringComparison.Ordinal) ? 1_000_000 : unit.StartsWith("ты", StringComparison.Ordinal) ? 1_000 : 1);
    }
}
