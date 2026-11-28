using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Domain.Tests;

/// <summary>Агентский договор пилота: агент — ИП на УСН «Доходы», банк платит по акту за месяц.</summary>
public class AgentAgreementTests
{
    private static readonly AgentRef Agent = new("agent-1", "Ирина Соколова", "Брокер «Опора»");
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static AgentAgreement Signed() =>
        AgentAgreement.Sign(Agent, "АД-2026/014", new DateOnly(2026, 9, 1), "ИП Соколова Ирина Андреевна", "772800000014", "326774600000014", Now);

    [Fact]
    public void Terms_follow_program_tariff_and_single_tax_regime()
    {
        var agreement = Signed();
        Assert.Equal(CommissionPolicy.Rate, agreement.Rate);
        Assert.Equal(CommissionPolicy.MaxAmount, agreement.MaxAmount);
        Assert.Equal(AgentTaxRegime.UsnIncome, agreement.TaxRegime);
        Assert.Equal(750m, AgentAgreement.TaxOn(12_500m));
    }

    [Fact]
    public void Payout_is_due_on_tenth_of_month_after_accrual()
    {
        var agreement = Signed();
        Assert.Equal(new DateOnly(2026, 12, 10), agreement.PayoutDue(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2026, 12, 10), agreement.PayoutDue(new DateTimeOffset(2026, 11, 30, 23, 59, 0, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2027, 1, 10), agreement.PayoutDue(new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero)));
    }

    [Theory]
    [InlineData("ООО «Опора»", "772800000014", "326774600000014")] // в пилоте только ИП
    [InlineData("ИП Соколова Ирина Андреевна", "7728000000", "326774600000014")] // ИНН юрлица
    [InlineData("ИП Соколова Ирина Андреевна", "772800000014", "1027700000000")] // ОГРН вместо ОГРНИП
    public void Only_individual_entrepreneur_can_sign(string legalName, string inn, string ogrnip) =>
        Assert.Throws<DomainException>(() => AgentAgreement.Sign(Agent, "АД-1", new DateOnly(2026, 9, 1), legalName, inn, ogrnip, Now));
}
