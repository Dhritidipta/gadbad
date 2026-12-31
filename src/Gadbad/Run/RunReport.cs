using Gadbad.Coping;

namespace Gadbad.Run;

/// <summary>What happened while the command ran against one scene.</summary>
public sealed record SceneResult(
    string Scene, int CommandExitCode, int Requests, IReadOnlyList<RuleUse> Rules, IReadOnlyList<Incident> Incidents)
{
    /// <summary>Says why the verdicts mean less than they seem to, or null when nothing is the matter.</summary>
    public string? Caveat => (Requests, Rules.Sum(r => r.Hits)) switch
    {
        (0, _) => $"No request came through the proxy. Point the app at the address in {RunOptions.AddressVariable}, or name its own variable with --env.",
        (_, 0) => "No fault struck, so nothing was tried.",
        _ => null,
    };
}

public static class RunReport
{
    public static string ForConsole(IReadOnlyList<SceneResult> results)
    {
        var lines = new List<string>();
        foreach (var result in results)
        {
            var counts = result.Incidents.CountBy(i => i.Verdict).ToDictionary();
            lines.Add($"{result.Scene}: {counts.GetValueOrDefault(Verdict.Good)} good, {counts.GetValueOrDefault(Verdict.Shaky)} shaky, "
                + $"{counts.GetValueOrDefault(Verdict.Bad)} bad. The command ended with {result.CommandExitCode}.");
            if (result.Caveat is { } caveat)
            {
                lines.Add($"  {caveat}");
            }

            foreach (var incident in result.Incidents.Where(i => CopingReport.IsProblem(i.Verdict)).OrderByDescending(i => i.Verdict))
            {
                lines.Add($"  {incident.Method} {incident.Path}: {incident.Headline}");
                lines.AddRange(incident.Findings.Where(f => CopingReport.IsProblem(f.Verdict)).Select(f => $"    {f.Verdict.ToString().ToLowerInvariant()}: {f.Text}"));
            }
        }

        return string.Join(Environment.NewLine, lines);
    }

    public static string ForMarkdown(IReadOnlyList<SceneResult> results)
    {
        List<string> lines =
        [
            "## How the app coped with failures", "",
            "| Scene | Good | Shaky | Bad | Requests | Faults | Command |", "| --- | --- | --- | --- | --- | --- | --- |",
        ];
        lines.AddRange(results.Select(r =>
            $"| {CopingReport.Escape(r.Scene)} | {CopingReport.Tally(r.Incidents)} | {r.Requests} | {r.Rules.Sum(u => u.Hits)} | {(r.CommandExitCode == 0 ? "passed" : $"failed with {r.CommandExitCode}")} |"));

        foreach (var result in results)
        {
            var details = CopingReport.Problems(result.Incidents, "####").ToList();
            if (result.Caveat is { } caveat)
            {
                details.InsertRange(0, ["", caveat]);
            }

            if (details.Count > 0)
            {
                lines.AddRange(["", $"### {CopingReport.Escape(result.Scene)}", .. details]);
            }
        }

        return string.Join('\n', lines) + "\n";
    }
}
