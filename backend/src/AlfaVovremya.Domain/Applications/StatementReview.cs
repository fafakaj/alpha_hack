using System.Globalization;
using System.Text.RegularExpressions;

namespace AlfaVovremya.Domain.Applications;

/// <summary>Сверяет просьбу о выписке только с файлами открытой заявки.</summary>
internal static partial class StatementReview
{
    internal static bool MentionsOtherRegister(string text) => OtherRegister().IsMatch(text);
    internal static bool MentionsAccountStatement(string? text) => text is not null
        && StatementWord().IsMatch(text) && AccountContext().IsMatch(text) && !OtherRegister().IsMatch(text);

    internal static bool ReportsStatementUpload(string? text) =>
        MentionsAccountStatement(text) && ReportedUpload().IsMatch(text!) && !text!.Contains('?');

    internal static bool ReceivedForRequest(LoanApplication application, ApplicationEvent request)
    {
        var message = request.Note!;
        var accounts = AccountNumber().Matches(message).Select(m => m.Value).Distinct().ToArray();
        if (accounts.Length == 0 || Period(message) is not { } dates) return false;
        return accounts.All(account => application.Documents.Any(d => d.Kind == DocumentKind.BankStatement
            && d.BankReceivedAt >= request.At && d.Statement is { HasDeclaredPeriod: true } s
            && s.Account == account && s.From <= dates.From && s.To >= dates.To));
    }

    internal static string Advice(LoanApplication application, string message, bool reportedUpload, bool optional, out bool needsUpload)
    {
        var files = application.Documents.Where(d => d.Kind == DocumentKind.BankStatement)
            .OrderBy(d => d.UploadedAt).ThenBy(d => d.Id).ToList();
        needsUpload = false;
        var prefix = reportedUpload ? $"Запись по заявке: {message}. " : $"Сообщение банка: {message}. ";
        if (files.Count == 0 && reportedUpload)
            return prefix + "В карточке этой заявки выписки не зарегистрированы. Есть ли подтверждение банка о получении по этой заявке?";
        var interval = Period(message);
        var inventory = files.Count == 0 ? "В карточке этой заявки выписки не зарегистрированы." :
            string.Join(" ", files.Select(Describe));
        string advice;
        if (interval is { } dates)
        {
            var accounts = AccountNumber().Matches(message).Select(m => m.Value).Distinct().ToArray();
            var covering = files.Where(d => d.Statement is { HasDeclaredPeriod: true } s
                && s.From <= dates.From && s.To >= dates.To && (accounts.Length == 0 || accounts.Contains(s.Account))).ToList();
            if (covering.Any(d => d.BankReceivedAt.HasValue))
                advice = "Период запроса покрыт файлом с подтверждением получения. Уточните у банка, подходит ли он по этому запросу.";
            else if (covering.Count > 0)
                advice = "Период запроса покрыт загруженным файлом. Подтвердил ли банк получение нужной версии?";
            else if (files.Count == 0 && !optional)
            {
                needsUpload = true;
                advice = $"Если выписку ещё не передавали другим каналом, подготовьте её за период {dates.From:dd.MM.yyyy}–{dates.To:dd.MM.yyyy}.";
            }
            else
                advice = "Покрытие всего периода одним файлом с подтверждением не установлено. Уточните, какую часть запроса банк уже принял.";
        }
        else if (reportedUpload && files.All(d => d.BankReceivedAt.HasValue))
            advice = "Подтверждения по перечисленным файлам есть. Остались ли у банка требования к периоду или комплекту счетов?";
        else if (files.Any(d => d.BankReceivedAt is null))
            advice = "Какие из загруженных выписок банк уже получил по этому запросу?";
        else if (RelativePeriod().IsMatch(message))
            advice = "Какие точные даты периода должен покрывать файл по этому запросу?";
        else
            advice = "Какой период должна покрывать выписка по этому запросу?";
        return prefix + inventory + " " + advice;
    }

    private static string Describe(ApplicationDocument file)
    {
        var period = file.Statement switch
        {
            { HasDeclaredPeriod: true } s => $"период {s.From:dd.MM.yyyy}–{s.To:dd.MM.yyyy}",
            { } s => $"в разборе даты {s.From:dd.MM.yyyy}–{s.To:dd.MM.yyyy}, полный период не подтверждён",
            null => "период файла не установлен",
        };
        var receipt = file.BankReceivedAt is { } at
            ? $"получение подтвердил {file.BankReceivedBy} {at.UtcDateTime:dd.MM.yyyy HH:mm} UTC"
            : "подтверждение получения отсутствует";
        return $"«{file.FileName}» (ID {file.Id}, {period}), загружен {file.UploadedAt.UtcDateTime:dd.MM.yyyy HH:mm} UTC, {receipt}.";
    }

    private static (DateOnly From, DateOnly To)? Period(string text)
    {
        var dates = DateToken().Matches(text);
        if (dates.Count != 2 || !PeriodRange().IsMatch(text)) return null;
        string[] formats = ["dd.MM.yyyy", "yyyy-MM-dd"];
        if (DateOnly.TryParseExact(dates[0].Value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)
            && DateOnly.TryParseExact(dates[1].Value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var to) && from <= to)
            return (from, to);
        return null;
    }

    [GeneratedRegex(@"(?:^|[,;]\s*|\b(?:я|мы)\s+)(?:уже\s+)?(?:загрузил[аи]?|передал[аи]?|отправил[аи]?|приложил[аи]?)\b", RegexOptions.IgnoreCase)] private static partial Regex ReportedUpload();
    [GeneratedRegex(@"\bвыписк[а-я]*\b", RegexOptions.IgnoreCase)] private static partial Regex StatementWord();
    [GeneratedRegex(@"сч[её]т|оборот|банк[а-я]*\s+выписк|банковск[а-я]*\s+выписк", RegexOptions.IgnoreCase)] private static partial Regex AccountContext();
    [GeneratedRegex(@"егрн|егрюл|егрип|реестр|протокол", RegexOptions.IgnoreCase)] private static partial Regex OtherRegister();
    [GeneratedRegex(@"(?<!\d)\d{20}(?!\d)")] private static partial Regex AccountNumber();
    [GeneratedRegex(@"(?<!\d)(?:\d{2}\.\d{2}\.\d{4}|\d{4}-\d{2}-\d{2})(?!\d)")] private static partial Regex DateToken();
    [GeneratedRegex(@"(?:за период\s+|с\s+)?(?:\d{2}\.\d{2}\.\d{4}|\d{4}-\d{2}-\d{2})\s*(?:по|до|[-–—])\s*(?:\d{2}\.\d{2}\.\d{4}|\d{4}-\d{2}-\d{2})", RegexOptions.IgnoreCase)] private static partial Regex PeriodRange();
    [GeneratedRegex(@"месяц|квартал|недел|за год", RegexOptions.IgnoreCase)] private static partial Regex RelativePeriod();
}
