using System.Globalization;
using System.Text;
using AlfaVovremya.Domain.Lending;

namespace AlfaVovremya.Api;

/// <summary>Выгрузка графика и операций (J3-R21): разделитель — точка с запятой, BOM и запятая в числах — открывается в Excel как есть.</summary>
public static class LoanCsv
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static IResult File(Loan loan, string? kind)
    {
        var operations = string.Equals(kind, "operations", StringComparison.OrdinalIgnoreCase);
        var text = operations ? Operations(loan) : Schedule(loan);
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray();
        return Results.File(bytes, "text/csv; charset=utf-8", $"K-{loan.Number}-{(operations ? "operations" : "schedule")}.csv");
    }

    public static string Schedule(Loan loan) => Table(["№", "Дата", "Платёж", "Основной долг", "Проценты", "Плата", "Внесено", "Версия графика"],
        loan.CurrentSchedule.Select(i => new[] { i.No.ToString(Ru), Day(i.DueOn), Money(i.Total), Money(i.Principal), Money(i.Interest), Money(i.Fee), Money(i.Paid), i.ScheduleVersion.ToString(Ru) }));

    public static string Operations(Loan loan) => Table(["№", "Дата", "Операция", "Сумма", "Основной долг", "Проценты", "Плата", "Пени", "Кто", "Примечание"],
        loan.Operations.OrderBy(o => o.No).Select(o => new[] { o.No.ToString(Ru), Day(o.BusinessDate), Name(o.Kind), Money(o.Amount), Money(o.Principal), Money(o.Interest), Money(o.Fee), Money(o.Penalty), o.Actor, o.Note ?? "" }));

    private static string Name(LoanOperationKind kind) => kind switch
    {
        LoanOperationKind.Disbursement => "Выдача",
        LoanOperationKind.Accrual => "Начисление",
        LoanOperationKind.Penalty => "Пени",
        LoanOperationKind.Payment => "Платёж",
        LoanOperationKind.AdvanceApplied => "Зачтён аванс",
        LoanOperationKind.EarlyRepayment => "Досрочное погашение",
        LoanOperationKind.AccountIncome => "Поступление на счёт",
        LoanOperationKind.Draw => "Использование лимита",
        LoanOperationKind.Refund => "Возврат переплаты",
        _ => "Сторно",
    };

    private static string Day(DateOnly day) => day.ToString("dd.MM.yyyy", Ru);
    private static string Money(decimal value) => value.ToString("0.00", Ru);

    private static string Table(string[] head, IEnumerable<string[]> rows) =>
        string.Join("\r\n", rows.Prepend(head).Select(r => string.Join(';', r.Select(Cell)))) + "\r\n";

    /// <summary>Текст, похожий на формулу, Excel выполнил бы: такие ячейки начинаем с апострофа.</summary>
    private static string Cell(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' && !decimal.TryParse(value, NumberStyles.Number, Ru, out _)) value = "'" + value;
        return value.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }
}
