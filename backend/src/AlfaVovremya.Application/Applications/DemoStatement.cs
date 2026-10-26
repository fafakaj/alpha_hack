using System.Globalization;
using System.Text;
using AlfaVovremya.Domain.Borrowers;

namespace AlfaVovremya.Application.Applications;

/// <summary>
/// Демо-выгрузка из банк-клиента другого банка в формате 1CClientBankExchange 1.03 (Windows-1251) —
/// синтетические операции по профилю счёта персоны: выручка каждый день, регулярные платежи по графику.
/// Заменяет предпринимателю «скачать выписку в своём банке»: на стенде её негде взять.
/// </summary>
public static class DemoStatement
{
    public const int Months = 6;

    public static byte[] Build(CompanyRegistration company, AccountProfile profile, DateOnly today)
    {
        var to = new DateOnly(today.Year, today.Month, 1).AddDays(-1);
        var from = new DateOnly(to.Year, to.Month, 1).AddMonths(1 - Months);
        var random = new Random(SeedOf(company.Inn));
        var account = "40802810" + company.Inn.PadLeft(12, '0')[^12..];
        var documents = new StringBuilder();
        decimal inflow = 0, outflow = 0;
        var number = 1;

        for (var day = from; day <= to; day = day.AddDays(1))
        {
            var income = Math.Round(profile.AvgDailyIncome * profile.Seasonality[day.Month - 1] * (1 + (decimal)(random.NextDouble() * 2 - 1) * profile.Noise), 2);
            if (income > 0)
            {
                inflow += income;
                Document(documents, number++, day, income, payer: ("Покупатели (эквайринг)", "7728168971", "30232810400000000001"), receiver: (company.Name, company.Inn, account), "Зачисление выручки по эквайрингу за " + day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), incoming: true);
            }
            foreach (var payment in profile.Recurring.Where(p => p.DueOn(day)))
            {
                outflow += payment.Amount;
                Document(documents, number++, day, payment.Amount, payer: (company.Name, company.Inn, account), receiver: (payment.Name, CounterpartyInn(payment.Name), "40702810" + CounterpartyInn(payment.Name) + "00"), payment.Name + " за " + day.ToString("MM.yyyy", CultureInfo.InvariantCulture), incoming: false);
            }
        }

        // Остаток на начало — остаток профиля, на конец — он же плюс обороты: у живой выписки начальный остаток не отрицательный
        var opening = Math.Max(0, profile.BalanceToday);
        var closing = opening + inflow - outflow;
        var text = new StringBuilder()
            .Append("1CClientBankExchange\r\nВерсияФормата=1.03\r\nКодировка=Windows\r\nОтправитель=Бухгалтерия предприятия\r\nПолучатель=\r\n")
            .Append($"ДатаСоздания={today:dd.MM.yyyy}\r\nДатаНачала={from:dd.MM.yyyy}\r\nДатаКонца={to:dd.MM.yyyy}\r\nРасчСчет={account}\r\n")
            .Append("СекцияРасчСчет\r\n")
            .Append($"ДатаНачала={from:dd.MM.yyyy}\r\nДатаКонца={to:dd.MM.yyyy}\r\nРасчСчет={account}\r\n")
            .Append($"НачальныйОстаток={Money(opening)}\r\nВсегоПоступило={Money(inflow)}\r\nВсегоСписано={Money(outflow)}\r\nКонечныйОстаток={Money(closing)}\r\n")
            .Append("КонецРасчСчет\r\n")
            .Append(documents)
            .Append("КонецФайла\r\n");
        return StatementEncoding.GetBytes(text.ToString());
    }

    private static Encoding StatementEncoding
    {
        get
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1251);
        }
    }

    private static void Document(StringBuilder sb, int number, DateOnly day, decimal amount, (string Name, string Inn, string Account) payer, (string Name, string Inn, string Account) receiver, string purpose, bool incoming)
    {
        var date = day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        sb.Append("СекцияДокумент=Платежное поручение\r\n")
            .Append($"Номер={number}\r\nДата={date}\r\nСумма={Money(amount)}\r\n")
            .Append($"ПлательщикСчет={payer.Account}\r\nПлательщикИНН={payer.Inn}\r\nПлательщик1={payer.Name}\r\n")
            .Append($"ПолучательСчет={receiver.Account}\r\nПолучательИНН={receiver.Inn}\r\nПолучатель1={receiver.Name}\r\n")
            .Append(incoming ? $"ДатаПоступило={date}\r\n" : $"ДатаСписано={date}\r\n")
            .Append($"ВидОплаты=01\r\nОчередность=5\r\nНазначениеПлатежа={purpose}\r\nКонецДокумента\r\n");
    }

    private static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Стабильный ИНН-заглушка контрагента по названию платежа: один получатель — один ИНН во всех месяцах.</summary>
    private static string CounterpartyInn(string name) => (7700000000L + (uint)SeedOf(name) % 99_999_999L).ToString(CultureInfo.InvariantCulture);

    private static int SeedOf(string key)
    {
        unchecked
        {
            var hash = (int)2166136261;
            foreach (var c in key) hash = (hash ^ c) * 16777619;
            return hash & int.MaxValue;
        }
    }
}
