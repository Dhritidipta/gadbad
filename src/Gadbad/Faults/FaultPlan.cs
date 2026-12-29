namespace Gadbad.Faults;

public sealed record AppliedFault(string RuleId, string Name, FaultKind Kind);

/// <summary>Everything that will go wrong with one request.</summary>
public sealed record FaultPlan
{
    public static readonly FaultPlan Nothing = new();

    public IReadOnlyList<AppliedFault> Applied { get; init; } = [];

    public int DelayMs { get; init; }

    public FaultSettings? Status { get; init; }

    public bool Drop { get; init; }

    public bool LoseAnswer { get; init; }

    public bool CutOff { get; init; }

    public int? BytesPerSecond { get; init; }

    public MangleStyle? Mangle { get; init; }
}
