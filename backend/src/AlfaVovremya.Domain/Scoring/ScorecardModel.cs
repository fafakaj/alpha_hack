using System.Text.Json;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;

namespace AlfaVovremya.Domain.Scoring;

/// <summary>
/// Обученная скоркарта (WoE + логрегрессия) из ml/train.py. Файл scorecard.json вшит в сборку:
/// движок и обучение используют одни и те же бины, баллы и отраслевую маржу.
/// </summary>
public sealed record ScorecardModel(
    string Version,
    string TrainedOn,
    ScoreScale Scale,
    IReadOnlyList<GradeBand> Grades,
    IReadOnlyDictionary<string, decimal> CfadsMargin,
    IReadOnlyList<FeatureBins> Features)
{
    private static readonly Lazy<ScorecardModel> EmbeddedModel = new(LoadEmbedded);

    public static ScorecardModel Embedded => EmbeddedModel.Value;

    public FeatureBins Feature(string name) =>
        Features.FirstOrDefault(f => f.Name == name) ?? throw new DomainException($"В скоркарте нет признака {name}");

    /// <summary>Доля оборота, которая остаётся на обслуживание долга (рентабельность продаж ФНС + амортизация).</summary>
    public decimal MarginFor(Industry industry) =>
        CfadsMargin.TryGetValue(industry.ToString().ToLowerInvariant(), out var margin)
            ? margin
            : throw new DomainException($"Нет отраслевой маржи для {industry}");

    /// <summary>PD по баллу: шкала PDO, балл = смещение + фактор × ln(шансы «хороший : плохой»).</summary>
    public double PdFromScore(int score)
    {
        var factor = Scale.Pdo / Math.Log(2);
        var offset = Scale.BaseScore - factor * Math.Log(Scale.BaseOdds);
        return 1 / (1 + Math.Exp((score - offset) / factor));
    }

    public RiskClass GradeFor(double pd) => Grades.First(g => pd <= g.MaxPd || g == Grades[^1]).Grade;

    public static ScorecardModel Parse(Stream json) =>
        JsonSerializer.Deserialize<ScorecardModel>(json, Options) ?? throw new DomainException("Пустой файл скоркарты");

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private static ScorecardModel LoadEmbedded()
    {
        using var stream = typeof(ScorecardModel).Assembly.GetManifestResourceStream("scorecard.json")
            ?? throw new DomainException("scorecard.json не вшит в сборку");
        return Parse(stream);
    }
}

public sealed record ScoreScale(int BaseScore, double BaseOdds, double Pdo, int BasePoints);

public sealed record GradeBand(RiskClass Grade, double MaxPd);

public sealed record FeatureBins(string Name, string Title, double Iv, IReadOnlyList<ScoreBin> Bins, int? MissingPoints)
{
    /// <summary>Баллы за значение признака: бины упорядочены, верхняя граница не включается.</summary>
    public (int Points, string Label) PointsFor(double? value)
    {
        if (value is null) return (MissingPoints ?? 0, "нет данных");
        var bin = Bins.First(b => b.Upper is null || value < b.Upper);
        return (bin.Points, bin.Label);
    }
}

public sealed record ScoreBin(double? Upper, int Points, string Label);
