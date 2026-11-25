using AlfaVovremya.Application.Agents;
using System.Text.RegularExpressions;

namespace AlfaVovremya.Application.Tests;

public sealed class DraftGateBoundaryTests
{
    [Fact]
    public void Every_registered_gate_uses_only_permitted_pre_consent_data()
    {
        var sourceRoot = new DirectoryInfo(AppContext.BaseDirectory);
        while (sourceRoot != null && !File.Exists(Path.Combine(sourceRoot.FullName, "backend", "AlfaVovremya.slnx")))
            sourceRoot = sourceRoot.Parent;
        Assert.NotNull(sourceRoot);

        var directory = Path.Combine(sourceRoot.FullName, "backend", "src", "AlfaVovremya.Application", "DraftChecks");
        var sources = Directory.GetFiles(directory, "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText).ToList();
        foreach (var type in DraftGates.Types.Values)
        {
            var declaration = new Regex(@"\bclass\s+" + Regex.Escape(type.Name) + @"\b");
            var source = Assert.Single(sources, text => declaration.IsMatch(text));
            Assert.DoesNotContain("AlfaVovremya.Domain.Scoring", source);
            Assert.DoesNotMatch(@"\b(CollectAsync|CollectMissingAsync|BureauRequestKind|Scorecard|DecisionEngine|SimulateAsync)\b", source);
            Assert.DoesNotMatch(@"\.(Decision|Snapshot|ParsedStatement|Pd|Score|Dscr|StopFactors)\b", source);
        }
    }
}
