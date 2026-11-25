using AlfaVovremya.Application.Agents;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Application.Tests;

public class DraftCheckPolicyTests
{
    private static DraftCheckList Results(CheckStatus status) =>
        new(2, DraftGates.Types.Keys.Select(code => new DraftCheck
        {
            Gate = code,
            Revision = 2,
            Status = code == "DOCS_READY" ? status : CheckStatus.Passed,
            Message = code == "DOCS_READY" ? "Нужен документ" : "Готово",
        }).ToList());

    [Theory]
    [InlineData(CheckStatus.Queued)]
    [InlineData(CheckStatus.Running)]
    [InlineData(CheckStatus.Superseded)]
    public void Unfinished_revision_cannot_be_sent_even_with_confirmation(CheckStatus status) =>
        Assert.Throws<DraftChecksPendingException>(() => DraftCheckPolicy.Validate(Results(status), true));

    [Fact]
    public void Missing_gate_requires_processing() =>
        Assert.Throws<DraftChecksPendingException>(() => DraftCheckPolicy.Validate(new DraftCheckList(1, []), true));

    [Fact]
    public void Agent_cannot_override_a_block() =>
        Assert.Contains("Нужен документ", Assert.Throws<DraftChecksBlockedException>(() => DraftCheckPolicy.Validate(Results(CheckStatus.Blocked), true)).Messages);

    [Fact]
    public void Failure_with_an_outstanding_retry_cannot_be_acknowledged()
    {
        var results = Results(CheckStatus.Failed);
        results.Items.First(c => c.Status == CheckStatus.Failed).RetryPending = true;
        Assert.Throws<DraftChecksPendingException>(() => DraftCheckPolicy.Validate(results, true));
    }

    [Theory]
    [InlineData(CheckStatus.Warning)]
    [InlineData(CheckStatus.Failed)]
    public void Warnings_and_exhausted_sources_require_an_auditable_confirmation(CheckStatus status)
    {
        Assert.Throws<DomainException>(() => DraftCheckPolicy.Validate(Results(status), false));
        Assert.Contains("DOCS_READY", DraftCheckPolicy.Validate(Results(status), true));
    }

    [Fact]
    public void Passing_all_gates_does_not_add_warning_to_history() =>
        Assert.Null(DraftCheckPolicy.Validate(Results(CheckStatus.Passed), false));
}
