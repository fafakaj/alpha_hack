using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Domain.Agents;

/// <summary>
/// Налоговый режим агента. В пилоте один: ИП на УСН «Доходы». Самозанятый не подходит — НПД нельзя применять
/// по агентским договорам (п. 5 ч. 2 ст. 4 422-ФЗ), а ООО и НДС усложнили бы акт без пользы для пилота.
/// </summary>
public enum AgentTaxRegime
{
    /// <summary>УСН «Доходы», 6%: налог агент платит сам, банк не налоговый агент. НДС нет, пока доход за год до 20 млн ₽ (ст. 145 НК РФ).</summary>
    UsnIncome,
}

/// <summary>
/// Агентский договор банка с агентом (гл. 52 ГК РФ). Один способ сотрудничества на пилот:
/// агент — ИП, действует от имени и за счёт банка, ищет клиентов и готовит заявки; решение, ставку и договор с клиентом
/// оставляет банку. Вознаграждение платит банк по ежемесячному отчёту агента (ст. 1008 ГК), клиент агенту не платит.
/// </summary>
public sealed class AgentAgreement
{
    /// <summary>Отчёт агента и акт — за календарный месяц; банк платит до этого числа следующего месяца.</summary>
    public const int DefaultPayoutDay = 10;

    /// <summary>Ставка налога на УСН «Доходы».</summary>
    public const decimal UsnIncomeTaxRate = 0.06m;

    private AgentAgreement()
    {
        // для EF Core
        AgentId = Number = LegalName = Inn = Ogrnip = string.Empty;
    }

    public Guid Id { get; private set; }
    public string AgentId { get; private set; }

    /// <summary>Номер договора, его же агент называет клиенту, а клиент может сверить в кабинете.</summary>
    public string Number { get; private set; }
    public DateOnly SignedOn { get; private set; }

    /// <summary>Сторона договора: «ИП Соколова Ирина Андреевна».</summary>
    public string LegalName { get; private set; }
    public string Inn { get; private set; }
    public string Ogrnip { get; private set; }
    public AgentTaxRegime TaxRegime { get; private set; }

    /// <summary>Доля выданной суммы и потолок на заявку — условия, зафиксированные в договоре при подписании.</summary>
    public decimal Rate { get; private set; }
    public decimal MaxAmount { get; private set; }
    public int PayoutDay { get; private set; }

    public static AgentAgreement Sign(AgentRef agent, string number, DateOnly signedOn, string legalName, string inn, string ogrnip, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(number) || number.Length > 30) throw new DomainException("Укажите номер договора до 30 символов");
        if (!legalName.StartsWith("ИП ", StringComparison.Ordinal)) throw new DomainException("В пилоте агент — индивидуальный предприниматель");
        if (inn.Length != 12 || !inn.All(char.IsAsciiDigit)) throw new DomainException("ИНН предпринимателя — 12 цифр");
        if (ogrnip.Length != 15 || !ogrnip.All(char.IsAsciiDigit)) throw new DomainException("ОГРНИП — 15 цифр");
        return new AgentAgreement
        {
            Id = Guid.CreateVersion7(now),
            AgentId = agent.Id,
            Number = number,
            SignedOn = signedOn,
            LegalName = legalName,
            Inn = inn,
            Ogrnip = ogrnip,
            TaxRegime = AgentTaxRegime.UsnIncome,
            Rate = CommissionPolicy.Rate,
            MaxAmount = CommissionPolicy.MaxAmount,
            PayoutDay = DefaultPayoutDay,
        };
    }

    /// <summary>До какого дня банк перечислит вознаграждение, начисленное в этот момент: акт за месяц начисления.</summary>
    public DateOnly PayoutDue(DateTimeOffset accruedAt)
    {
        var month = new DateOnly(accruedAt.Year, accruedAt.Month, 1).AddMonths(1);
        return month.AddDays(PayoutDay - 1);
    }

    /// <summary>Налог агента с вознаграждения — ориентир для кабинета: платит сам агент, банк перечисляет всю сумму.</summary>
    public static decimal TaxOn(decimal amount) => Math.Round(amount * UsnIncomeTaxRate, 2, MidpointRounding.AwayFromZero);
}
