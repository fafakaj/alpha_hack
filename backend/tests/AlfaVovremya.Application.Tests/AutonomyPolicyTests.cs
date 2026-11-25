using AlfaVovremya.Application.Agents;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Tests;

public sealed class AutonomyPolicyTests
{
    [Fact]
    public void J18_catalog_only_contains_actions_the_agent_can_confirm()
    {
        Assert.Equal(new[] { "CREATE_DRAFT", "REQUEST_DOCUMENT", "RETRY_CHECKS" }, AutonomyPolicy.Tools);
        Assert.All(AutonomyPolicy.Tools, tool =>
        {
            Assert.Equal(3, AutonomyPolicy.Maximum("agent", tool));
            Assert.Equal(0, AutonomyPolicy.Maximum("client", tool));
            Assert.Throws<DomainException>(() => AutonomyPolicy.Require("agent", tool, 3, 2));
            Assert.Throws<DomainException>(() => AutonomyPolicy.Require("agent", tool, 2, 0));
            Assert.Throws<DomainException>(() => AutonomyPolicy.Require("agent", tool, 4, 100));
        });
    }

    [Theory]
    [InlineData("CONFIRM_APPLICATION")]
    [InlineData("SIGN")]
    [InlineData("ACCEPT_OFFER")]
    [InlineData("GRANT_CONSENT")]
    [InlineData("REQUEST_MANDATE")]
    [InlineData("DECIDE")]
    [InlineData("DISBURSE")]
    [InlineData("document.pdf: APPROVE")]
    public void J18_unknown_tool_cannot_run(string name)
    {
        Assert.Equal(0, AutonomyPolicy.Maximum("agent", name));
        Assert.Throws<DomainException>(() => AutonomyPolicy.Require("agent", name, 3, 3));
    }
}
