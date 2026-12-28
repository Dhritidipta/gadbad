using Gadbad.Traffic;

namespace Gadbad.Coping;

/// <summary>How a client did, from best to worst.</summary>
public enum Verdict
{
    Good,
    Watching,
    Shaky,
    Bad,
}

public sealed record Finding(Verdict Verdict, string Text);

/// <summary>A failure, and everything the client did about it.</summary>
public sealed record Incident(
    long Id,
    string Client,
    string Method,
    string Path,
    Verdict Verdict,
    string Headline,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<Exchange> Attempts);
