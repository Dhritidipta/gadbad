using System.Text.RegularExpressions;
using Gadbad.Faults;

namespace Gadbad.Coping;

/// <summary>A rule and how often it struck.</summary>
public sealed record RuleUse(FaultRule Rule, int Hits);

/// <summary>Writes the judgements as Markdown, ready for a pull request, an issue or a build summary.</summary>
public static partial class CopingReport
{
    private const int Examples = 10;

    public static string Write(IReadOnlyList<Incident> incidents, IEnumerable<RuleUse> rules)
    {
        List<string> lines = ["## How the app coped with failures", ""];

        var used = rules.Where(use => use.Rule.Enabled && use.Hits > 0).ToList();
        if (used.Count > 0)
        {
            lines.AddRange(["Faults used:", "", .. used.Select(Describe), ""]);
        }

        lines.AddRange(["| Client | Good | Shaky | Bad |", "| --- | --- | --- | --- |"]);
        lines.AddRange(incidents.GroupBy(ClientOf).Select(client => $"| {Escape(client.Key)} | {Tally(client)} |"));
        lines.AddRange(Problems(incidents, "###"));
        return string.Join('\n', lines) + "\n";
    }

    /// <summary>The number of good, shaky and bad incidents, as three cells of a table.</summary>
    public static string Tally(IEnumerable<Incident> incidents)
    {
        var counts = incidents.CountBy(i => i.Verdict).ToDictionary();
        return string.Join(" | ", new[] { Verdict.Good, Verdict.Shaky, Verdict.Bad }.Select(v => counts.GetValueOrDefault(v)));
    }

    /// <summary>The incidents that need a look, under a heading. Empty when there are none.</summary>
    public static IEnumerable<string> Problems(IEnumerable<Incident> incidents, string headingMarks)
    {
        var problems = incidents.Where(i => IsProblem(i.Verdict)).OrderByDescending(i => i.Verdict).ToList();
        if (problems.Count == 0)
        {
            return [];
        }

        List<string> lines = ["", $"{headingMarks} What to look at", ""];
        foreach (var incident in problems.Take(Examples))
        {
            lines.Add($"- **{incident.Headline}** `{incident.Method} {incident.Path}` ({Escape(ClientOf(incident))}, {Attempts(incident)})");
            lines.AddRange(incident.Findings.Where(f => IsProblem(f.Verdict)).Select(f => $"  - {f.Verdict.ToString().ToLowerInvariant()}: {f.Text}"));
        }

        if (problems.Count > Examples)
        {
            lines.AddRange(["", $"And {problems.Count - Examples} more."]);
        }

        return lines;
    }

    public static bool IsProblem(Verdict verdict) => verdict is Verdict.Shaky or Verdict.Bad;

    public static string Escape(string text) => MarkdownSigns().Replace(text, @"\$0");

    private static string ClientOf(Incident incident) => incident.Client.Length > 0 ? incident.Client : "unnamed client";

    private static string Describe(RuleUse use)
    {
        var method = use.Rule.Method == FaultRule.AnyMethod ? "any method" : use.Rule.Method;
        return $"- {Escape(use.Rule.Name)}: {use.Rule.Chance}% of {method} `{use.Rule.Path}`, struck {Count(use.Hits, "time")}";
    }

    private static string Attempts(Incident incident)
    {
        var (first, last) = (incident.Attempts[0], incident.Attempts[^1]);
        var seconds = (last.StartedAt.AddMilliseconds(last.FinishedMs ?? 0) - first.StartedAt).TotalSeconds;
        return $"{Count(incident.Attempts.Count, "attempt")} in {FormattableString.Invariant($"{seconds:0.0}")} s";
    }

    private static string Count(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    [GeneratedRegex(@"[\\|*_`\[\]<>]")]
    private static partial Regex MarkdownSigns();
}
