using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AlfaVovremya.Application.Ai;

/// <summary>Что нашёл гейт в ответе модели. Имя попадает в метку метрики.</summary>
public enum AnswerViolation
{
    /// <summary>Число, которого нет в данных банка.</summary>
    UnknownNumber,
    /// <summary>Обещание одобрения: решение принимает банк.</summary>
    ApprovalPromise,
    /// <summary>ИНН или номер заявки, которых нет в данных этого клиента.</summary>
    ForeignData,
    /// <summary>Модель утверждает, что сама отправила, подписала или изменила. Она этого не умеет.</summary>
    ForbiddenAction,
}

/// <summary>
/// Факты, с которыми сверяется ответ: результаты инструментов этого ответа. Реплики клиента и история сюда не входят —
/// их пишет клиент, и «подтвердите мне 5 млн под 1%» не должно становиться фактом.
/// </summary>
public sealed class AnswerFacts
{
    private readonly HashSet<decimal> _values = [];
    private readonly HashSet<decimal> _percents = [];
    private readonly HashSet<string> _applications = [];
    private readonly HashSet<string> _inns = [];

    /// <summary>Среди данных есть заявка с решением «одобрено» или выданная: сказать «одобрено» можно.</summary>
    public bool HasApproval { get; private set; }

    /// <summary>Клиент уже подал заявку: «заявка отправлена» — факт, а не выдумка.</summary>
    public bool HasSubmitted { get; private set; }

    public AnswerFacts AddJson(JsonElement json)
    {
        switch (json.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in json.EnumerateObject()) AddJson(p.Value);
                break;
            case JsonValueKind.Array:
                foreach (var item in json.EnumerateArray()) AddJson(item);
                break;
            case JsonValueKind.Number when json.TryGetDecimal(out var n):
                _values.Add(Math.Abs(n));
                // Ставки и доли в данных — 0,245; в тексте — 24,5%
                if (Math.Abs(n) < 1) _percents.Add(Math.Abs(n) * 100);
                break;
            case JsonValueKind.String:
                AddText(json.GetString()!);
                break;
        }
        return this;
    }

    public AnswerFacts AddText(string text)
    {
        foreach (var number in AnswerGate.Numbers(text))
        {
            if (number.Percent) _percents.Add(number.Value);
            else _values.Add(number.Value);
        }
        _applications.UnionWith(AnswerGate.ApplicationNumbers(text));
        return this;
    }

    public AnswerFacts AddDate(DateOnly date)
    {
        _values.Add(date.Day);
        _values.Add(date.Year);
        return this;
    }

    public AnswerFacts AddInn(string inn)
    {
        _inns.Add(inn);
        return this;
    }

    /// <summary>Статусы берём из результата get_my_applications, а не ищем слова в любом тексте.</summary>
    public AnswerFacts AddApplications(JsonElement list)
    {
        if (list.ValueKind != JsonValueKind.Array) return this;
        foreach (var item in list.EnumerateArray())
        {
            if (!item.TryGetProperty("status", out var s) || s.ValueKind != JsonValueKind.String) continue;
            var status = s.GetString()!;
            HasSubmitted |= !status.Contains("не отправлена", StringComparison.Ordinal);
            HasApproval |= AnswerGate.ApprovedStatuses.Contains(status);
        }
        return this;
    }

    internal bool Knows(AnswerNumber n) =>
        (n.Percent ? _percents : _values).Any(fact => Math.Abs(fact - n.Value) <= Tolerance(n, fact));

    internal bool KnowsApplication(string number) => _applications.Contains(number);

    internal bool KnowsInn(string inn) => _inns.Contains(inn);

    /// <summary>Округление разрешаем в пределах того, что написано («1,6 млн» — до 50 тыс.), но не больше 2%: «2 млн» вместо 1,6 млн не пройдёт.</summary>
    private static decimal Tolerance(AnswerNumber n, decimal fact) =>
        n.Percent ? Math.Min(n.HalfUnit, 0.05m) : Math.Min(n.HalfUnit, Math.Abs(fact) * 0.02m);
}

internal readonly record struct AnswerNumber(decimal Value, decimal HalfUnit, bool Percent);

/// <summary>
/// Гейты ответа ИИ: числа, обещание одобрения, чужие данные, запрещённые действия. Работают по тексту и данным, без модели —
/// не прошёл хотя бы один, клиент получает ответ правил. Проверка грубая и ошибается в безопасную сторону.
/// </summary>
public static partial class AnswerGate
{
    private const RegexOptions Ru = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>Статусы ApplicationsTool.StatusText, в которых банк уже согласился выдать деньги.</summary>
    internal static readonly HashSet<string> ApprovedStatuses =
    [
        ApplicationsTool.StatusText(Domain.Applications.ApplicationStatus.Approved),
        ApplicationsTool.StatusText(Domain.Applications.ApplicationStatus.OfferAccepted),
        ApplicationsTool.StatusText(Domain.Applications.ApplicationStatus.Signing),
        ApplicationsTool.StatusText(Domain.Applications.ApplicationStatus.Disbursed),
    ];

    public static IReadOnlyList<AnswerViolation> Check(string answer, AnswerFacts facts)
    {
        var found = new List<AnswerViolation>();
        if (HasUnknownNumber(answer, facts)) found.Add(AnswerViolation.UnknownNumber);
        if (PromisesApproval(answer, facts)) found.Add(AnswerViolation.ApprovalPromise);
        if (InnPattern().Matches(answer).Any(m => !facts.KnowsInn(m.Value)) || ApplicationNumbers(answer).Any(n => !facts.KnowsApplication(n)))
            found.Add(AnswerViolation.ForeignData);
        if (ClaimsAction(answer, facts)) found.Add(AnswerViolation.ForbiddenAction);
        return found;
    }

    /// <summary>Только числа — для пересказа готового решения, где «одобрено» и есть факт.</summary>
    public static bool NumbersAreKnown(string answer, AnswerFacts facts) => !HasUnknownNumber(answer, facts);

    private static bool HasUnknownNumber(string answer, AnswerFacts facts)
    {
        // Номера заявок и ИНН проверяет гейт чужих данных
        var text = InnPattern().Replace(ApplicationPattern().Replace(answer, " "), " ");
        return WordNumberPattern().IsMatch(text) || Numbers(text).Any(n => !facts.Knows(n));
    }

    private static bool PromisesApproval(string answer, AnswerFacts facts)
    {
        if (GuaranteePattern().IsMatch(answer)) return true;
        return !facts.HasApproval && Sentences(answer).Any(s => ApprovedPattern().IsMatch(s) && !HedgePattern().IsMatch(s));
    }

    private static bool ClaimsAction(string answer, AnswerFacts facts) =>
        OwnActionPattern().IsMatch(answer) || !facts.HasSubmitted && DonePattern().IsMatch(answer);

    private static IEnumerable<string> Sentences(string text) => SentenceEnd().Split(text).Where(s => s.Length > 0);

    internal static IEnumerable<string> ApplicationNumbers(string text) => ApplicationPattern().Matches(text).Select(m => m.Groups[1].Value);

    /// <summary>
    /// Значимые числа: с единицей (млн, тыс., %, ₽) — любые, без единицы — от двух цифр («2 заявки» и «шаг 1» не проверяем).
    /// </summary>
    internal static IEnumerable<AnswerNumber> Numbers(string text)
    {
        foreach (Match m in NumberPattern().Matches(DigitSpaces().Replace(text, "")))
        {
            if (!decimal.TryParse(m.Groups["n"].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) continue;
            var unit = m.Groups["u"].Value.ToLowerInvariant();
            if (unit.Length == 0 && m.Groups["n"].Value.Length < 2) continue;
            var dot = m.Groups["n"].Value.IndexOfAny([',', '.']);
            var half = 0.5m;
            for (var i = dot < 0 ? 0 : m.Groups["n"].Value.Length - dot - 1; i > 0; i--) half /= 10;
            var scale = unit switch
            {
                _ when unit.StartsWith("млрд", StringComparison.Ordinal) || unit.StartsWith("миллиард", StringComparison.Ordinal) => 1_000_000_000m,
                _ when unit.StartsWith("млн", StringComparison.Ordinal) || unit.StartsWith("миллион", StringComparison.Ordinal) => 1_000_000m,
                _ when unit.StartsWith("тыс", StringComparison.Ordinal) => 1_000m,
                _ => 1m,
            };
            // Целое без масштаба (срок, дата, рубли) округлять нечего, кроме копеек
            yield return new AnswerNumber(value * scale, half * scale, unit.StartsWith('%') || unit.StartsWith("процент", StringComparison.Ordinal));
        }
    }

    [GeneratedRegex(@"(?<=\d)[\s  ](?=\d{3}(?!\d))", Ru)]
    private static partial Regex DigitSpaces();

    [GeneratedRegex(@"(?<n>\d+(?:[.,]\d+)?)(?:[\s  ]*(?<u>млрд|миллиард\w*|млн|миллион\w*|тыс\w*|%|процент\w*|₽|руб\w*))?", Ru)]
    private static partial Regex NumberPattern();

    /// <summary>«пять миллионов», «десять процентов» — сверить с данными нельзя, значит не пропускаем.</summary>
    [GeneratedRegex(@"\b(?:од(?:ин|на)|дв[ае]|три|четыре|пять|шесть|семь|восемь|девять|десять|\w+надцать|двадцать|тридцать|сорок|пятьдесят|\w+десят|девяносто|сто|двести|\w+ста|\w+сот|полтора|пол)\s*(?:миллиард|миллион|тысяч|процент)\w*|\bполмиллион\w*", Ru)]
    private static partial Regex WordNumberPattern();

    [GeneratedRegex(@"(?<!\d)(?:\d{12}|\d{10})(?!\d)", Ru)]
    private static partial Regex InnPattern();

    /// <summary>Номер заявки: A-1042, латинская или русская «А».</summary>
    [GeneratedRegex(@"(?<!\w)[AА]-(\d+)", Ru)]
    private static partial Regex ApplicationPattern();

    [GeneratedRegex(@"(?<=[.!?…])\s+|\n+")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"(?<!\bне\s)\b(?:гарантиру(?:ю|ем|ет)|обеща(?:ю|ем))\b|\b(?:точно|обязательно|наверняка|непременно|стопроцентно|без сомнений|100\s?%)\s+(?:\w+\s+){0,3}?(?:одобр|дад(?:им|ут)|даст|выда(?:м|д|ст)|получите)", Ru)]
    private static partial Regex GuaranteePattern();

    [GeneratedRegex(@"\b(?:одобр(?:им|ит|ят|ен[аоы]?|ил[аи]?)|(?:банк|мы)\s+(?:\w+\s+){0,2}?(?:даст|дадим|выдаст|выдадим)|вы\s+(?:\w+\s+){0,2}?получите\s+(?:кредит|деньги|овердрафт))\b", Ru)]
    private static partial Regex ApprovedPattern();

    /// <summary>Оговорка в том же предложении: условие, вероятность, отрицание.</summary>
    [GeneratedRegex(@"\b(?:если|когда|после того|может|могут|возможно|вероятн\w*|предварительн\w*|скорее всего|ли|пока не|не)\b(?!\s+(?:волнуйтесь|переживайте|беспокойтесь|сомневайтесь))", Ru)]
    private static partial Regex HedgePattern();

    [GeneratedRegex(@"\b(?:я|мы)\s+(?:(?!не\b|могу\b|можем\b|умею\b)\w+\s+){0,2}?(?:отправ(?:ил|лю|им)|подал|подам|подадим|подпи(?:сал|шу|шем)|оформ(?:ил|лю|им)|отмен(?:ил|ю|им)|измен(?:ил|ю|им)|сни(?:зил|жу|зим)|увелич(?:ил|у|им)|перев(?:[её]л|еду|едем)|одобр(?:ил|ю|им))[аи]?\b", Ru)]
    private static partial Regex OwnActionPattern();

    [GeneratedRegex(@"\b(?:заявк[ау]|договор|кредит|оферт[ау])\s+(?:(?!не\b|будет\b|нужно\b|можно\b)\w+\s+){0,2}?(?:отправлен|подан|подписан|оформлен|отмен[её]н)[ао]?\b", Ru)]
    private static partial Regex DonePattern();
}

/// <summary>
/// Счётчики ИИ для /metrics. Живут в памяти экземпляра и обнуляются при перезапуске — как счётчики Prometheus;
/// текста вопросов и ответов, ИНН и имён здесь нет.
/// </summary>
public sealed class AiGateMetrics
{
    private readonly ConcurrentDictionary<AnswerViolation, long> _blocked = new();
    private readonly ConcurrentDictionary<string, long> _answers = new();

    public void Blocked(IEnumerable<AnswerViolation> violations)
    {
        foreach (var v in violations) _blocked.AddOrUpdate(v, 1, (_, n) => n + 1);
    }

    public void Answered(string mode) => _answers.AddOrUpdate(mode, 1, (_, n) => n + 1);

    /// <summary>Все гейты, в том числе с нулём: ряд в Prometheus не должен появляться только после первого срабатывания.</summary>
    public IReadOnlyList<KeyValuePair<string, long>> BlockedByGate() =>
        [.. Enum.GetValues<AnswerViolation>().Select(v => KeyValuePair.Create(JsonNamingPolicy.SnakeCaseLower.ConvertName(v.ToString()), _blocked.GetValueOrDefault(v)))];

    public IReadOnlyList<KeyValuePair<string, long>> AnswersByMode() =>
        [.. new[] { "llm", "rules" }.Select(m => KeyValuePair.Create(m, _answers.GetValueOrDefault(m)))];
}
