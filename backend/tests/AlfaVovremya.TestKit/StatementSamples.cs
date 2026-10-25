using System.Globalization;
using System.Text;

namespace AlfaVovremya.TestKit;

/// <summary>
/// Выписка в формате 1CClientBankExchange по профилю счёта персоны: ежедневные поступления от покупателей
/// и регулярные платежи. Тот же формат выгружает scripts/make_statement.py для демо и e2e.
/// </summary>
public static class StatementSamples
{
    public static byte[] OneC(Persona persona, DateOnly to, int months = 6, string? ownerInn = null)
    {
        var inn = ownerInn ?? persona.Inn;
        var from = to.AddMonths(-months).AddDays(1);
        var ru = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("1CClientBankExchange");
        sb.AppendLine("ВерсияФормата=1.03");
        sb.AppendLine("Кодировка=Windows");
        sb.AppendLine($"ДатаНачала={from:dd.MM.yyyy}");
        sb.AppendLine($"ДатаКонца={to:dd.MM.yyyy}");
        sb.AppendLine("СекцияРасчСчет");
        sb.AppendLine("РасчСчет=40802810900000012345");
        sb.AppendLine("КонецРасчСчет");
        var n = 1;
        void Doc(DateOnly date, decimal amount, bool incoming, string counterparty, string purpose)
        {
            sb.AppendLine("СекцияДокумент=Платежное поручение");
            sb.AppendLine($"Номер={n++}");
            sb.AppendLine($"Дата={date:dd.MM.yyyy}");
            sb.AppendLine($"Сумма={amount.ToString("0.00", ru)}");
            sb.AppendLine($"ПлательщикИНН={(incoming ? "0098765437" : inn)}");
            sb.AppendLine($"Плательщик1={(incoming ? counterparty : persona.Registration.Name)}");
            sb.AppendLine($"ПолучательИНН={(incoming ? inn : "0000000018")}");
            sb.AppendLine($"Получатель1={(incoming ? persona.Registration.Name : counterparty)}");
            sb.AppendLine(incoming ? $"ДатаПоступило={date:dd.MM.yyyy}" : $"ДатаСписано={date:dd.MM.yyyy}");
            sb.AppendLine($"НазначениеПлатежа={purpose}");
            sb.AppendLine("КонецДокумента");
        }
        var account = persona.Account;
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            var income = Math.Round(account.AvgDailyIncome * account.Seasonality[d.Month - 1], 2);
            Doc(d, income, true, "Эквайринг и покупатели", "Поступления от покупателей");
            foreach (var p in account.Recurring.Where(r => r.DueOn(d)))
                Doc(d, p.Amount, false, p.Name, p.Name);
        }
        sb.AppendLine("КонецФайла");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}
