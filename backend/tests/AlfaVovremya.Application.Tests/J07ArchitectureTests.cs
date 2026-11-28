using System.Reflection;
using System.Text.RegularExpressions;

namespace AlfaVovremya.Application.Tests;

/// <summary>J7-R5: границы слоёв и модулей. Новая связь между модулями — осознанное решение: её дописывают в список ниже вместе с причиной.</summary>
public class J07ArchitectureTests
{
    private static readonly string Src = FindSrc();

    private static readonly string[] Modules = ["Agents", "Ai", "AiAgent", "Applications", "Autonomy", "Companies", "DraftChecks", "Feed", "Lending", "Metrics", "Notifications", "Offers", "Pipeline", "Recommendations"];

    /// <summary>Чьими хранилищами кто пользуется. Своим — всегда можно.</summary>
    private static readonly Dictionary<string, string[]> ForeignPorts = new()
    {
        ["Applications"] = ["ILoanRepository"], // лимиты и дубли: остаток и закрытие берутся из кредита
        ["Agents"] = ["ILoanApplicationRepository"],
        ["Companies"] = ["ILoanApplicationRepository", "ILoanRepository"], // прогноз и обязательства
        ["DraftChecks"] = ["ILoanApplicationRepository", "IAgentRepository", "ILoanRepository", "IOfferRepository"], // гейты только читают
        ["Feed"] = ["ILoanApplicationRepository", "ILoanRepository"],
        ["Lending"] = ["ILoanApplicationRepository", "IDocumentStore", "IOfferRepository"], // заявка кредита и повод пересчитать предложения
        ["Metrics"] = ["ILoanApplicationRepository", "IAgentRepository", "IFeedRepository"],
        ["Offers"] = ["ILoanApplicationRepository", "ILoanRepository", "IAgentRepository"],
        ["Pipeline"] = ["ILoanApplicationRepository", "ILoanRepository"],
        ["Recommendations"] = ["ILoanApplicationRepository", "ILoanRepository"],
        ["Ai"] = [],
        ["AiAgent"] = [], // ИИ-ассистент собирает досье через сервисы заявок, подбора и компании — чужих хранилищ не трогает
        ["Autonomy"] = [],
        ["Notifications"] = [],
    };

    private static readonly Dictionary<string, string> PortOwner = new()
    {
        ["ILoanApplicationRepository"] = "Applications", ["IDocumentStore"] = "Applications", ["ILoanRepository"] = "Lending", ["IAgentRepository"] = "Agents",
        ["IOfferRepository"] = "Offers", ["IFeedRepository"] = "Feed", ["INotificationRepository"] = "Notifications", ["IDraftCheckRepository"] = "DraftChecks", ["IAiActionRepository"] = "Autonomy",
    };

    [Fact]
    // verifies: J7-R5
    public void Layers_look_only_inwards()
    {
        static string[] References(string assembly) => [.. Assembly.Load(assembly).GetReferencedAssemblies().Select(a => a.Name!)];
        Assert.DoesNotContain(References("AlfaVovremya.Domain"), n => n.StartsWith("AlfaVovremya", StringComparison.Ordinal) || n.Contains("EntityFramework", StringComparison.Ordinal) || n.Contains("AspNetCore", StringComparison.Ordinal));
        Assert.DoesNotContain(References("AlfaVovremya.Application"), n => n is "AlfaVovremya.Infrastructure" or "AlfaVovremya.Api" || n.Contains("EntityFramework", StringComparison.Ordinal) || n.Contains("Npgsql", StringComparison.Ordinal) || n.Contains("AWSSDK", StringComparison.Ordinal));
        Assert.DoesNotContain("AlfaVovremya.Api", References("AlfaVovremya.Infrastructure"));
    }

    [Fact]
    public void Module_folder_equals_namespace()
    {
        foreach (var file in Files("AlfaVovremya.Application"))
        {
            var module = Module(file);
            if (module is null) continue;
            Assert.Contains($"namespace AlfaVovremya.Application.{module};", File.ReadAllText(file), StringComparison.Ordinal);
        }
        Assert.Equal(Modules, Directory.GetDirectories(Path.Combine(Src, "AlfaVovremya.Application")).Select(Path.GetFileName).Where(d => d is not ("bin" or "obj")).Order().ToArray());
    }

    [Fact]
    // verifies: J7-R5
    public void Foreign_repositories_are_used_only_from_the_agreed_list()
    {
        var violations = new List<string>();
        foreach (var file in Files("AlfaVovremya.Application"))
        {
            if (Module(file) is not { } module) continue;
            var text = File.ReadAllText(file);
            foreach (var (port, owner) in PortOwner)
                if (owner != module && Regex.IsMatch(text, $@"\b{port}\b") && !ForeignPorts[module].Contains(port))
                    violations.Add($"{module}/{Path.GetFileName(file)} → {port}");
        }
        Assert.Empty(violations);
    }

    [Fact]
    // verifies: J7-R5
    public void J17_R4_draft_gates_know_nothing_about_scoring()
    {
        foreach (var file in Files("AlfaVovremya.Application").Concat(Files("AlfaVovremya.Domain")).Where(f => f.Contains($"{Path.DirectorySeparatorChar}DraftChecks{Path.DirectorySeparatorChar}")))
            Assert.DoesNotMatch(@"using AlfaVovremya\.Domain\.Scoring|DecisionEngine|BureauRequestKind|\bCollectAsync\b|StopFactor|\.Dscr\b|\.Pd\b", File.ReadAllText(file));
    }

    [Fact]
    public void Autonomy_cannot_reach_decisions_signatures_or_money()
    {
        foreach (var file in Files("AlfaVovremya.Application").Where(f => f.Contains($"{Path.DirectorySeparatorChar}Autonomy{Path.DirectorySeparatorChar}")))
            Assert.DoesNotMatch(@"AcceptOffer|\.Sign\(|SignAsync|DecideAsync|ConfirmByClient|ConfirmDraft|RequestAsync|ApproveTranche", File.ReadAllText(file));
    }

    [Fact]
    public void Clients_and_agents_never_get_the_risk_assessment_types()
    {
        var api = File.ReadAllText(Path.Combine(Src, "AlfaVovremya.Api", "OfferEndpoints.cs"));
        Assert.DoesNotMatch(@"\bInternal\b\s*[,)]|OfferInternal|\.Internal\b", api);
    }

    /// <summary>Связи модулей сейчас образуют циклы — список известен и не растёт. Разрыв: общие порты и события, docs/extending.md.</summary>
    [Fact]
    // verifies: J7-R5
    public void Module_cycles_do_not_grow()
    {
        var edges = Modules.ToDictionary(m => m, _ => new HashSet<string>());
        foreach (var file in Files("AlfaVovremya.Application"))
            if (Module(file) is { } module)
                foreach (Match m in Regex.Matches(File.ReadAllText(file), @"(?:AlfaVovremya\.Application\.|\b)(" + string.Join('|', Modules) + @")(?:;|\.[A-Z])"))
                    if (m.Value.Contains("AlfaVovremya.Application", StringComparison.Ordinal) && m.Groups[1].Value != module) edges[module].Add(m.Groups[1].Value);
        var mutual = edges.SelectMany(e => e.Value.Where(to => edges[to].Contains(e.Key) && string.CompareOrdinal(e.Key, to) < 0).Select(to => $"{e.Key}↔{to}")).Order().ToArray();
        // Лимит заявки ↔ заявка кредита; счётчики ленты в метриках ↔ код события; обработчик дней ↔ очередь
        string[] known = ["Applications↔Lending", "Feed↔Metrics", "Lending↔Pipeline"];
        Assert.Empty(mutual.Except(known));
    }

    private static string? Module(string file)
    {
        var folder = Path.GetRelativePath(Path.Combine(Src, "AlfaVovremya.Application"), file).Split(Path.DirectorySeparatorChar);
        return folder.Length > 1 ? folder[0] : null;
    }

    private static IEnumerable<string> Files(string project) => Directory.EnumerateFiles(Path.Combine(Src, project), "*.cs", SearchOption.AllDirectories)
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static string FindSrc()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "AlfaVovremya.Domain"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "src");
    }
}
