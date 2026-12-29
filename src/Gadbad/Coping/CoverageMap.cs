using Gadbad.Faults;
using Gadbad.Traffic;

namespace Gadbad.Coping;

/// <summary>The kinds of trouble that every endpoint should be tried with. Several faults can cause the same one.</summary>
public enum Trouble
{
    Slow,
    Error,
    NoAnswer,
    LostAnswer,
    OddData,
}

/// <summary>How often an endpoint met one kind of trouble. The verdict is the worst so far, or null if there is none yet.</summary>
public sealed record CoverageCell(Trouble Trouble, int Times, Verdict? Verdict);

/// <summary>One endpoint, with a cell for each kind of trouble that makes sense for it.</summary>
public sealed record CoverageRow(string Method, string Path, int Requests, IReadOnlyList<CoverageCell> Cells);

/// <summary>Shows which endpoints were tried with which trouble, and so what is left to try.</summary>
public static class CoverageMap
{
    public static IReadOnlyList<CoverageRow> Draw(IReadOnlyList<Exchange> traffic, DateTimeOffset now)
    {
        var verdicts = VerdictsByTrouble(CopingAnalyst.FindIncidents(traffic, now));
        return
        [
            .. traffic
                .Where(CopingAnalyst.IsRelevant)
                .GroupBy(Endpoint)
                .OrderBy(group => group.Key.Path, StringComparer.Ordinal).ThenBy(group => group.Key.Method, StringComparer.Ordinal)
                .Select(group => new CoverageRow(
                    group.Key.Method,
                    group.Key.Path,
                    group.Count(),
                    [
                        .. Enum.GetValues<Trouble>()
                            .Where(trouble => MakesSense(trouble, group.Key.Method))
                            .Select(trouble => new CoverageCell(
                                trouble,
                                group.Count(exchange => TroublesOf(exchange).Contains(trouble)),
                                verdicts.TryGetValue((group.Key, trouble), out var verdict) ? verdict : null)),
                    ])),
        ];
    }

    private static Dictionary<((string Method, string Path) Endpoint, Trouble Trouble), Verdict> VerdictsByTrouble(IEnumerable<Incident> incidents) =>
        incidents
            .Where(incident => incident.Verdict != Verdict.Watching)
            .SelectMany(incident => incident.Attempts
                .SelectMany(TroublesOf)
                .Distinct()
                .Select(trouble => (Key: (Endpoint(incident.Attempts[0]), trouble), incident.Verdict)))
            .GroupBy(judged => judged.Key, judged => judged.Verdict)
            .ToDictionary(group => group.Key, group => group.Max());

    private static (string Method, string Path) Endpoint(Exchange exchange) => (exchange.Method, PathShape.Of(exchange.Path));

    private static IEnumerable<Trouble> TroublesOf(Exchange exchange) => exchange.Faults.Select(fault => TroubleFrom(fault.Kind)).Distinct();

    private static Trouble TroubleFrom(FaultKind kind) => kind switch
    {
        FaultKind.Delay or FaultKind.Drip => Trouble.Slow,
        FaultKind.Status => Trouble.Error,
        FaultKind.Drop or FaultKind.CutOff => Trouble.NoAnswer,
        FaultKind.LoseAnswer => Trouble.LostAnswer,
        FaultKind.Mangle => Trouble.OddData,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "This fault needs a kind of trouble."),
    };

    /// <summary>When nothing changes on the API, a lost answer is the same to everyone as no answer.</summary>
    private static bool MakesSense(Trouble trouble, string method) =>
        trouble != Trouble.LostAnswer || !(HttpMethods.IsGet(method) || HttpMethods.IsHead(method));
}
