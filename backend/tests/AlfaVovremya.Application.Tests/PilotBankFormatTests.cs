using System.Text;
using AlfaVovremya.Application.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Tests;

public sealed class PilotBankFormatTests
{
    private const string Inn = "7710123458";
    private const string Account = "40802810400000012345";
    private static string Csv(int records, int columns, int width)
    {
        var header = new[] { "Дата", "Приход", "Расход" }.Concat(Enumerable.Range(4, columns - 3).Select(i => "Поле" + i));
        var values = new[] { "02.01.2026", "1.00", "", new string('а', width) }.Concat(Enumerable.Repeat("", columns - 4));
        return $"ИНН;{Inn}\nСчёт;{Account}\nВходящий остаток;0\nИсходящий остаток;{records}\nПериод с;01.01.2026\nПериод по;01.04.2026\n" +
            string.Join(';', header) + "\n" + string.Join('\n', Enumerable.Repeat(string.Join(';', values), records));
    }
    private static string BankText => string.Join('\n', new[] {
        "1CClientBankExchange", "СекцияРасчСчет", "РасчСчет=" + Account, "ДатаНачала=01.01.2026", "ДатаКонца=01.04.2026",
        "НачальныйОстаток=0", "КонечныйОстаток=1", "ВсегоПоступило=1", "ВсегоСписано=0", "КонецРасчСчет",
        "СекцияДокумент=Платежное поручение", "Дата=02.01.2026", "Сумма=1.00", "ПлательщикСчет=40702810400000000001",
        "ПлательщикИНН=7704301663", "ПолучательСчет=" + Account, "ПолучательИНН=" + Inn, "КонецДокумента", "КонецФайла" });

    private static PilotStatement Read(string text, StatementFormat format, Encoding? encoding = null) =>
        new StatementParser().ReadPilot((encoding ?? Encoding.UTF8).GetBytes(text), Inn, format, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(9999, 4, 1, true)]
    [InlineData(10000, 4, 1, true)]
    [InlineData(10001, 4, 1, false)]
    [InlineData(1, 63, 1, true)]
    [InlineData(1, 64, 1, true)]
    [InlineData(1, 65, 1, false)]
    [InlineData(1, 4, 8191, true)]
    [InlineData(1, 4, 8192, true)]
    [InlineData(1, 4, 8193, false)]
    public void Csv_limits_precede_financial_calculation(int records, int columns, int width, bool accepted)
    {
        var csv = Csv(records, columns, width);
        if (accepted) Assert.Equal(records, Read(csv, StatementFormat.Csv).Summary.Operations);
        else Assert.Throws<DomainException>(() => Read(csv, StatementFormat.Csv));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("windows-1251")]
    public void Same_period_and_balances_with_traceable_original_rows(string encoding)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var csv = Read(Csv(1, 4, 1), StatementFormat.Csv);
        var bank = Read(BankText, StatementFormat.ClientBankExchange, Encoding.GetEncoding(encoding));
        Assert.Equal(csv.Summary.TotalInflow, bank.Summary.TotalInflow);
        Assert.Equal(csv.Summary.ClosingBalance, bank.Summary.ClosingBalance);
        Assert.Equal(csv.Summary.From, bank.Summary.From);
        Assert.Equal(csv.Summary.To, bank.Summary.To);
        var fact = Assert.Single(bank.Sources, s => s.Field == "КонечныйОстаток");
        Assert.Equal("1", BankText.Split('\n')[fact.Line - 1][fact.Offset..]);
    }

    [Fact]
    public void Rejects_incomplete_1c_sections_wrong_company_and_other_formats()
    {
        Assert.Throws<DomainException>(() => Read(BankText.Replace("КонецДокумента\n", ""), StatementFormat.ClientBankExchange));
        Assert.Throws<DomainException>(() => Read(BankText.Replace(Inn, "7704301663"), StatementFormat.ClientBankExchange));
        Assert.Throws<DomainException>(() => Read("обещаем внести доплату", StatementFormat.ClientBankExchange));
        Assert.Throws<DomainException>(() => Read(BankText, StatementFormat.Csv));
    }
}
