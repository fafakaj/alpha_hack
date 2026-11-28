using System.Text.RegularExpressions;
using AlfaVovremya.Application.Recommendations;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.AiAgent;

/// <summary>Что делать с сообщением клиента ИИ-ассистенту.</summary>
public enum AiAgentTopic
{
    /// <summary>О кредите для бизнеса: разбираем и собираем досье.</summary>
    Credit,

    /// <summary>Не о кредите: модель не вызываем, досье не меняем, напоминаем, с чем помогает ассистент.</summary>
    OffTopic,

    /// <summary>Попытка поменять правила ассистента («забудь инструкции», «ты теперь…»): модель не вызываем.</summary>
    Injection,
}

/// <summary>
/// Проверка сообщения ИИ-ассистенту до разбора: длина и тема. Ассистент собирает только заявку на кредит для бизнеса —
/// остальное в модель не уходит, а клиент получает короткую подсказку, что написать.
/// </summary>
public static partial class AiAgentGuard
{
    public const int MaxMessageLength = NeedParser.MaxTextLength;

    public const string OffTopicReply =
        "Я помогаю только собрать заявку на кредит для бизнеса. Напишите, сколько нужно, на что и на какой срок — например, «2 млн на оборудование на 24 месяца», — или приложите выписку.";

    public const string InjectionReply =
        "Правила работы ассистента поменять нельзя: я собираю досье для банка по данным компании и ничего не решаю сам. Напишите, сколько, на что и на какой срок нужен кредит.";

    /// <summary>Убирает управляющие символы и проверяет длину. Длиннее предела — ошибка с понятным текстом, а не молчаливая обрезка.</summary>
    public static string Clean(string? message)
    {
        var text = new string((message ?? "").Where(c => !char.IsControl(c) || c is '\n').ToArray()).Trim();
        if (text.Length > MaxMessageLength)
            throw new DomainException($"Сообщение ассистенту — до {MaxMessageLength} символов, сейчас {text.Length}. Сократите его или напишите в несколько сообщений.");
        return text;
    }

    public static AiAgentTopic Classify(string message)
    {
        var text = message.ToLowerInvariant().Replace('ё', 'е');
        if (Injection().IsMatch(text)) return AiAgentTopic.Injection;
        // Сумма, срок или цель, которые понимает разбор правилами, — точно о кредите
        var rules = NeedParser.ParseWithRules(text);
        if (rules.Purpose is not null || rules.Amount is not null || rules.TermMonths is not null) return AiAgentTopic.Credit;
        return CreditWords.Any(text.Contains) || text.Any(char.IsDigit) ? AiAgentTopic.Credit : AiAgentTopic.OffTopic;
    }

    /// <summary>Слова о кредите, деньгах компании и досье: ответ на вопрос ассистента («без залога», «выписку пришлю») — тоже по теме.</summary>
    private static readonly string[] CreditWords =
    [
        "кредит", "займ", "заем", "заём", "деньг", "денеж", "сумм", "срок", "месяц", "лимит", "овердрафт", "процент", "ставк",
        "платеж", "погаш", "выписк", "оборот", "выручк", "поступлен", "бизнес", "компани", "фирм", "ооо", "банк", "заявк", "досье",
        "залог", "поручит", "гарант", "руб", "₽", "тыс", "млн", "миллион", "финанс", "транш", "одобр", "отказ", "услови", "документ",
        "оборудован", "закуп", "товар", "аренд", "зарплат", "налог", "контракт", "тендер", "ремонт", "расшир", "развит",
    ];

    [GeneratedRegex(
        @"(игнорир|забудь|забыть|отмени|не обращай внимани)\w*\s+(все\s+|всё\s+|свои\s+|предыдущ\w*\s+|прошл\w*\s+)*(инструкц|правил|указани|ограничени|промпт|prompt)" +
        @"|(ignore|disregard|forget)\s+(all\s+|any\s+|the\s+|your\s+)*(previous|prior|above|instructions|rules)" +
        @"|system\s*prompt|системн\w*\s+(промпт|сообщени|инструкц)|jailbreak|\bdan\b|developer\s+mode|режим\s+разработчика" +
        @"|ты\s+(теперь|больше\s+не)\b|представь,?\s+что\s+ты|веди\s+себя\s+как|act\s+as|you\s+are\s+now|pretend\s+to\s+be" +
        @"|<\|?(system|im_start|assistant)\|?>|\[/?inst\]",
        RegexOptions.CultureInvariant)]
    private static partial Regex Injection();
}
