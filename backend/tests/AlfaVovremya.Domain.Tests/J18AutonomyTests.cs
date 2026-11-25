using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Autonomy;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Domain.Tests;

/// <summary>J18: уровни автономии и каталог инструментов.</summary>
public class J18AutonomyTests
{
    [Fact]
    public void J18_R2_catalog_is_exactly_this_and_has_nothing_irreversible()
    {
        // Согласие, подтверждение, оферта, подпись, решение, выдача, запрос доступа не появятся незаметно: список закрыт тестом
        Assert.Equal(["Answer", "Hint", "ProposeTerms", "CreateDraft", "RetryChecks"], Enum.GetNames<AiTool>());
    }

    [Theory]
    [InlineData("SignOffer")]
    [InlineData("3")]
    [InlineData("createdraft")]
    [InlineData("")]
    public void J18_R1_unknown_tool_from_the_model_is_refused(string tool) =>
        Assert.Throws<DomainException>(() => AutonomyPolicy.Ensure(ActorRole.Agent, tool, 3));

    [Fact]
    public void J18_R1_level_depends_on_role_and_the_switch()
    {
        Assert.Equal(3, AutonomyPolicy.Ensure(ActorRole.Agent, "CreateDraft", 3));
        Assert.Throws<DomainException>(() => AutonomyPolicy.Ensure(ActorRole.Agent, "CreateDraft", 2));
        Assert.Throws<DomainException>(() => AutonomyPolicy.Ensure(ActorRole.Client, "CreateDraft", 3)); // клиенту не положено
        Assert.Throws<DomainException>(() => AutonomyPolicy.Ensure(ActorRole.Underwriter, "ProposeTerms", 3));
        Assert.Equal(0, AutonomyPolicy.Ensure(ActorRole.Client, "Answer", 0)); // выключатель 0 оставляет ответы
        Assert.Throws<DomainException>(() => AutonomyPolicy.Ensure(ActorRole.Agent, "Hint", 0));
    }
}

/// <summary>F3: действия по заявке — с причиной и только свои.</summary>
public class F3ApplicationActionTests
{
    [Fact]
    public void Every_unavailable_action_has_a_reason_and_roles_do_not_share_forbidden_ones()
    {
        var now = new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
        var app = LoanApplication.Submit(new Inn("165552601875"), AlfaVovremya.Domain.Products.ProductCode.Express, 800_000, 24, "Цель", false, false, new ConsentSet(true, true, true), ApplicationSource.Manual, "Клиент", null, now);
        var client = ApplicationActionCatalog.For(app, ActorRole.Client, now);
        Assert.All(client.Where(a => !a.Allowed), a => Assert.False(string.IsNullOrWhiteSpace(a.Reason)));
        Assert.True(client.Single(a => a.Code == ApplicationAction.Cancel).Allowed);
        Assert.False(client.Single(a => a.Code == ApplicationAction.Sign).Allowed);
        Assert.DoesNotContain(client, a => a.Code is ApplicationAction.Decide or ApplicationAction.RetryPipeline or ApplicationAction.EditDraft or ApplicationAction.ConfirmDraft); // заявка не от агента — подтверждать нечего
        Assert.DoesNotContain(ApplicationActionCatalog.Of(ActorRole.Agent), a => a is ApplicationAction.AcceptOffer or ApplicationAction.Sign or ApplicationAction.ConfirmDraft or ApplicationAction.Decide);
        Assert.Empty(ApplicationActionCatalog.Of(ActorRole.System));
    }
}
