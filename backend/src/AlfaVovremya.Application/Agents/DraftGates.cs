using AlfaVovremya.Domain.DraftChecks;

namespace AlfaVovremya.Application.Agents;

public static class DraftGates
{
    public static string Name(DraftGateCode code) => System.Text.Json.JsonNamingPolicy.SnakeCaseUpper.ConvertName(code.ToString());

    public static IEnumerable<string> For(Domain.Applications.ApplicationChannel channel) =>
        channel == Domain.Applications.ApplicationChannel.Agent ? Types.Keys :
            Types.Keys.Where(k => k != Name(DraftGateCode.MandateValid));

    public static IReadOnlyDictionary<string, Type> Types { get; } = new Dictionary<string, Type>
    {
        [Name(DraftGateCode.ClientActive)] = typeof(DraftChecks.ClientActiveGate),
        [Name(DraftGateCode.MandateValid)] = typeof(DraftChecks.MandateValidGate),
        [Name(DraftGateCode.TermsAllowed)] = typeof(DraftChecks.TermsAllowedGate),
        [Name(DraftGateCode.NoDuplicate)] = typeof(DraftChecks.NoDuplicateGate),
        [Name(DraftGateCode.DocsReady)] = typeof(DraftChecks.DocsReadyGate),
        [Name(DraftGateCode.TurnoverKnown)] = typeof(DraftChecks.TurnoverKnownGate),
        [Name(DraftGateCode.DataFresh)] = typeof(DraftChecks.DataFreshGate),
        [Name(DraftGateCode.OfferMatch)] = typeof(DraftChecks.OfferMatchGate),
    };
}
