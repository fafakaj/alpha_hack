using System.Text.RegularExpressions;

namespace AlfaVovremya.Domain.Applications;

/// <summary>Разбирает только однозначные сообщения. Не меняет банковское решение или условия заявки.</summary>
public static partial class BankMessage
{
    internal static CollateralFinding? EffectiveFinding(ApplicationEvent? observation)
    {
        if (observation?.CollateralFinding != CollateralFinding.ClarifyMessage) return observation?.CollateralFinding;
        // Прежние записи хранят общий результат. Учитываем новые правила, сохраняя исходную историю.
        var interpreted = Interpret(observation.Note);
        return interpreted is CollateralFinding.RequiredStatement or CollateralFinding.RequiredDocument or CollateralFinding.AwaitBank
            ? interpreted : CollateralFinding.ClarifyMessage;
    }
    public static CollateralFinding Interpret(string? evidence)
    {
        if (evidence is null || evidence.Length > 400) return CollateralFinding.ClarifyMessage;
        var text = evidence.ToLowerInvariant().Replace('ё', 'е');
        // Совет передать выписку может содержать предупреждение о риске будущего отказа.
        // При других решениях или поручениях в том же сообщении сохраняем ручную сверку.
        if (OptionalStatement().IsMatch(text)) return CollateralFinding.OptionalStatement;
        if (!text.Contains('?') && !UncertainOrCompleted().IsMatch(text) && !CustomerRequest().IsMatch(text))
        {
            var request = DocumentRequest().Match(text);
            if (request.Success)
                return request.Groups["statement"].Success && !StatementReview.MentionsOtherRegister(text)
                    ? CollateralFinding.RequiredStatement : CollateralFinding.RequiredDocument;
        }
        if (text.Contains('?') || DisputedOrFinal().IsMatch(text)) return CollateralFinding.ClarifyMessage;

        var larger = LargerOffer().IsMatch(text);
        var shortfall = InsufficientSecurity().IsMatch(text);
        var checking = BankChecking().IsMatch(text) || WaitForBankReply().IsMatch(text) || SentForReview().IsMatch(text);
        if (larger && !shortfall && !checking) return CollateralFinding.LargerAmount;
        if (shortfall && !larger && !checking) return CollateralFinding.CoverageShortfall;
        if (!larger && !shortfall && !checking && LowerBankValuation().IsMatch(text)) return CollateralFinding.LowerValuation;
        if (checking && !larger && !shortfall && !AdditionalRequest().IsMatch(text)
            && !UncertainOrCompleted().IsMatch(NoCustomerAction().Replace(text, ""))) return CollateralFinding.AwaitBank;
        return CollateralFinding.ClarifyMessage;
    }

    // Отрицание возможности, просьба самого клиента и окончательное решение требуют сверки с аналитиком.
    [GeneratedRegex(@"\b(?:отказ\w*|отклон\w*|отклони\w*|просроч\w*|отмен\w*|отозв\w*|не\s+(?:мож\w*|смог\w*|готов\w*|предлага\w*|одобр\w*|увелич\w*|требуется\s+(?:залог|обеспечение))|(?:просим|прошу|хотим|хочу|если|возможно[, ])\s*|(?:клиент|заемщик)\s+(?:прос\w*|хоч\w*|предлож\w*))\b")]
    private static partial Regex DisputedOrFinal();

    [GeneratedRegex(@"\b(?:(?:смож\w*|смогут|можем|может|готов\w*|предлага\w*|предлож\w*|одобр\w*)\b[^.!?;]{0,60}\b(?:(?:увелич\w*|повыс\w*)\s+(?:сумм\w*|лимит\w*)|(?:большую|большей)\s+сумм\w*|сумм\w*\s+(?:по)?больше)|(?:одобрен\w*|решени\w*)\b[^.!?;]{0,40}\bсумм\w*[^.!?;]{0,26}\bпревыш\w*\s+(?:первоначальн\w*|запрошенн\w*)\s+(?:запрос\w*|сумм\w*))")]
    private static partial Regex LargerOffer();

    [GeneratedRegex(@"\b(?:(?:не\s+хват\w*|недоста\w*|недостаточ\w*)\b[^.!?;]{0,38}\b(?:обеспечени\w*|залог\w*)|(?:обеспечени\w*|залог\w*)\b[^.!?;]{0,35}\b(?:недостаточно|не\s+хват\w*))\b")]
    private static partial Regex InsufficientSecurity();

    [GeneratedRegex(@"\b(?:банк оценил|оценка банка)\b[^.!?;]{0,52}\b(?:дешевле|ниже)\b")]
    private static partial Regex LowerBankValuation();

    [GeneratedRegex(@"\b(?:на\s+рассмотрении|(?:провер\w*|рассматрива\w*)\s+(?:служб\w*\s+безопасности|банк\w*|заявк\w*)|(?:банк|служба безопасности)\s+проверяет)\b")]
    private static partial Regex BankChecking();

    [GeneratedRegex(@"(?:^|(?<=[.!;]))\s*от нас (?:в этот период )?ничего не требовалось[.!]?(?=\s|$)")]
    private static partial Regex NoCustomerAction();

    [GeneratedRegex(@"^\s*(?:пожалуйста[, ]+)?(?:ожидайте|дождитесь|ждите)\s+(?:ответа|решения)(?:\s+(?:банка|в чате(?: поддержки)?|от поддержки))?[.!]?\s*$")]
    private static partial Regex WaitForBankReply();

    [GeneratedRegex(@"\b(?:пришлите|предоставьте|требуются|направьте|подпишите|ожидаем\s+от|нужны\s+документы)\b")]
    private static partial Regex AdditionalRequest();

    [GeneratedRegex(@"\b(?:запросил[аи]?|запрашивает|просит|просим|попросил[аи]?|пришлите|предоставьте|направьте|приложите)\s+(?:(?:у нас|у меня|предоставить|прислать|приложить|копию|банковскую|свежую|финансовую|налоговую|бухгалтерскую|кредитный|ещ[её]\s+одну)\s+){0,3}(?:(?<statement>выписк[уи])|договор[а-я]*|декларац[а-я]+|баланс|отчет[а-я]*|документ[а-я]*)\b")]
    private static partial Regex DocumentRequest();

    [GeneratedRegex(@"\b(?:клиент\w*|заемщик\w*|предприниматель\w*|я|мы)\s+(?:(?:сам[аи]?|у банка)\s+)?(?:запрос\w*|прос\w*|попрос\w*)\b|\bу банка\b")]
    private static partial Regex CustomerRequest();

    [GeneratedRegex(@"\b(?:не|если|возможно|можно|рекоменду\w*|отказ\w*|одобрен\w*|отклон\w*|отмен\w*|получил[аи]?|получена|необязательно|загрузил[аи]?|(?:отправил[аи]?|передал[аи]?)\s+(?:е[её]|выписку|файл)|выписку\s+(?:передал\w*|отправил\w*)|по возможности|при необходимости)\b")]
    private static partial Regex UncertainOrCompleted();

    [GeneratedRegex(@"\b(?:заявк[ау]|документы|комплект)\s+(?:уже\s+)?(?:ушл[аи]|передан[аы]?|отправлен[аы]?|отправили|передали|принята)\s+на\s+рассмотрение\b")]
    private static partial Regex SentForReview();

    [GeneratedRegex(@"^\s*рекоменд(?:ую|уем)\s+(?:по возможности\s+)?(?:подгрузить|приложить|предоставить)\s+(?:по возможности\s+)?(?:банковск\w+\s+)?выписк[уи](?:\s*,\s*(?:так как|поскольку)\s+без\s+[^.!?,;:]{1,60}\s+(?:вероят\w*|риск|с большей вероятностью)\s+[^.!?,;:]{0,32}отказ\w*)?[.!]?\s*$")]
    private static partial Regex OptionalStatement();
}
