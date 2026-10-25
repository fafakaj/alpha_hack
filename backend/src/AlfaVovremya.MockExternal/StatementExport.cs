using System.Globalization;
using System.Text;

namespace AlfaVovremya.MockExternal;

/// <summary>
/// Выписка «другого банка» в формате 1CClientBankExchange по профилю счёта: ежедневные поступления (с сезонностью,
/// днём недели и шумом) и регулярные платежи. Детерминирована по ИНН — одна компания всегда даёт одну выписку.
/// </summary>
public static class StatementExport
{
    public static string OneC(PersonaSeed p, DateOnly to, int months = 6)
    {
        var from = to.AddMonths(-months).AddDays(1);
        var inv = CultureInfo.InvariantCulture;
        var rng = new Random(Seed(p.Company.Inn));
        var retailLike = p.Company.Industry is "horeca" or "retail";
        var sb = new StringBuilder();
        sb.AppendLine("1CClientBankExchange");
        sb.AppendLine("ВерсияФормата=1.03");
        sb.AppendLine("Кодировка=Windows");
        sb.AppendLine("Отправитель=Интернет-банк (синтетика)");
        sb.AppendLine($"ДатаНачала={from:dd.MM.yyyy}");
        sb.AppendLine($"ДатаКонца={to:dd.MM.yyyy}");
        sb.AppendLine("СекцияРасчСчет");
        sb.AppendLine("РасчСчет=40702810000000000001");
        sb.AppendLine($"КонечныйОстаток={p.Cash.BalanceToday.ToString("0.00", inv)}");
        sb.AppendLine("КонецРасчСчет");
        var n = 1;
        void Doc(DateOnly date, decimal amount, bool incoming, string counterparty, string purpose)
        {
            sb.AppendLine("СекцияДокумент=Платежное поручение");
            sb.AppendLine($"Номер={n++}");
            sb.AppendLine($"Дата={date:dd.MM.yyyy}");
            sb.AppendLine($"Сумма={amount.ToString("0.00", inv)}");
            sb.AppendLine($"ПлательщикИНН={(incoming ? "0098765437" : p.Company.Inn)}");
            sb.AppendLine($"Плательщик1={(incoming ? counterparty : p.Company.Name)}");
            sb.AppendLine($"ПолучательИНН={(incoming ? p.Company.Inn : "0000000018")}");
            sb.AppendLine($"Получатель1={(incoming ? p.Company.Name : counterparty)}");
            sb.AppendLine(incoming ? $"ДатаПоступило={date:dd.MM.yyyy}" : $"ДатаСписано={date:dd.MM.yyyy}");
            sb.AppendLine($"НазначениеПлатежа={purpose}");
            sb.AppendLine("КонецДокумента");
        }
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            var weekend = d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var weekday = retailLike ? (weekend ? 1.35m : 0.86m) : (weekend ? 0.35m : 1.26m);
            var noise = 1 + (decimal)(rng.NextDouble() * 2 - 1) * p.Cash.Noise;
            var income = Math.Round(p.Cash.AvgDailyIncome * p.Cash.Seasonality[d.Month - 1] * weekday * noise, 2);
            if (income > 0) Doc(d, income, true, retailLike ? "Эквайринг: оплата картами покупателей" : "Оплата от заказчиков", "Поступления от покупателей");
            foreach (var r in p.Cash.Recurring.Where(r => r.DayOfMonth == d.Day && (r.Months is null || r.Months.Contains(d.Month - 1))))
                Doc(d, r.Amount, false, r.Name, r.Name);
        }
        sb.AppendLine("КонецФайла");
        return sb.ToString();
    }

    private static int Seed(string text)
    {
        var h = 2166136261u;
        foreach (var ch in text) h = unchecked((h ^ ch) * 16777619u);
        return unchecked((int)(h ^ 0x5bd1e995));
    }
}
