using System.Text.RegularExpressions;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Domain.Applications;

/// <summary>Записанный агентом источник, от кого ждём ответ и где его проверить.</summary>
public sealed record ContactAgreement(Turn Owner, string Channel, string Evidence, DateTimeOffset? PromisedAt,
    DateTimeOffset? CheckAt)
{
    public ContactAgreement Validated()
    {
        if (Owner is not (Turn.Client or Turn.Bank or Turn.Agent) || string.IsNullOrWhiteSpace(Channel)
            || Channel.Trim().Length > 80 || string.IsNullOrWhiteSpace(Evidence) || Evidence.Trim().Length > 300)
            throw new DomainException("Укажите участника, канал (до 80 символов) и основание договорённости (до 300 символов)");
        return this with { Channel = Channel.Trim(), Evidence = Evidence.Trim(),
            PromisedAt = PromisedAt?.ToUniversalTime(), CheckAt = CheckAt?.ToUniversalTime() };
    }

    internal static string Time(DateTimeOffset value) => value.ToOffset(TimeSpan.FromHours(3)).ToString("dd.MM.yyyy HH:mm") + " МСК";
    public string Description()
    {
        var who = Owner switch { Turn.Bank => "банк", Turn.Client => "клиент", _ => "агент" };
        var promise = PromisedAt is { } due ? $"Согласованный срок — {Time(due)}." : "Срок ответа не согласован.";
        var check = CheckAt is { } at ? $" Внутренняя проверка — {Time(at)}." : "";
        return $"Ожидается ответ: {who}. Канал: {Channel}. {promise}{check}";
    }

    public NextStep ForAgent(DateTimeOffset now)
    {
        var separator = ".!?…".Contains(Evidence[^1]) ? " " : ". ";
        var details = Evidence + separator + Description();
        if (Owner == Turn.Agent)
            return new(Turn.Agent, true, StepAction.CheckContact, "Подготовить ответ по договорённости", $"{details} Проверьте, передан ли ваш ответ. Если ещё нет, отправьте его по согласованному каналу.");
        if (PromisedAt is { } due && now >= due)
            return new(Turn.Agent, true, StepAction.CheckContact, "Проверить ответ по заявке",
                $"{details} Проверьте, поступил ли ответ в указанном канале. Если ответа нет, уточните статус у ответственного.");
        if (CheckAt is { } check && now >= check)
            return new(Turn.Agent, true, StepAction.CheckContact, "Время внутренней проверки",
                $"{details} Проверьте канал и карточку. Оснований считать обещание просроченным сейчас нет.");
        return new(Owner, false, StepAction.None, "Дождаться согласованного контакта", $"{details} Дождитесь ответа в указанном канале.");
    }
}

internal static partial class ApplicationReference
{
    // Внутренний номер кабинета имеет префикс A-. Число в дате и номер обращения не являются номером заявки.
    internal static void Check(LoanApplication application, string text)
    {
        if (CardNumber().Matches(text).Any(m => !long.TryParse(m.Groups[1].Value, out var n) || n != application.Number)
            || ApplicantInn().Matches(text).Any(m => m.Groups[1].Value != application.CompanyInn))
            throw new DomainException($"Реквизиты сообщения отличаются от открытой заявки A-{application.Number}. Сверьте номер заявки и ИНН заявителя.");
    }

    internal static bool IsDecisionToVerify(string text) => Refusal().IsMatch(text) || MultipleApplicants().IsMatch(text);
    internal static string Question(LoanApplication a, string text)
    {
        var filed = a.SubmittedAt is { } at ? $" Подана {at.ToOffset(TimeSpan.FromHours(3)):dd.MM.yyyy}." : "";
        return CardNumber().IsMatch(text)
            ? $"Номер совпадает с A-{a.Number}. Сверьте официальный статус этой заявки с решением банка."
            : $"Сверьте решение с карточкой A-{a.Number}, ИНН {a.CompanyInn}.{filed} Какой номер заявки и какого заявителя указал банк?";
    }
    internal static string? TimingQuestion(string text)
    {
        if (EndOfBusinessDay().IsMatch(text))
            return "В какой день банк последний раз обещал позвонить? Уточните, какое время стороны считали концом рабочего дня, прежде чем записать срок.";
        return RelativeWait().IsMatch(text) ? "Когда именно был разговор? Запишите согласованный срок и канал проверки." : null;
    }

    [GeneratedRegex(@"(?<![\p{L}\d])[AА]-(\d+)(?![\p{L}\d-])", RegexOptions.IgnoreCase)] private static partial Regex CardNumber();
    [GeneratedRegex(@"\bИНН\s+заявителя\s*[:№]?\s*(\d{10,12})\b", RegexOptions.IgnoreCase)] private static partial Regex ApplicantInn();
    [GeneratedRegex(@"\b(?:отклонили|отклонена|отказали|отказано)\b", RegexOptions.IgnoreCase)] private static partial Regex Refusal();
    [GeneratedRegex(@"\bИП\b.{0,60}\bООО\b|\bООО\b.{0,60}\bИП\b", RegexOptions.IgnoreCase)] private static partial Regex MultipleApplicants();
    [GeneratedRegex(@"в течение\s+\d+\s*(?:[-‐]?х\s*)?час.{0,60}(?:появится|ответим|сообщим)", RegexOptions.IgnoreCase)] private static partial Regex RelativeWait();
    [GeneratedRegex(@"\bдо конца рабочего дня\s+(?:мне\s+|вам\s+)?(?:обязательно\s+)?(?:позвонят|позвоним|перезвонят|перезвоним)\b", RegexOptions.IgnoreCase)] private static partial Regex EndOfBusinessDay();
}
