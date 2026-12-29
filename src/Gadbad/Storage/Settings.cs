using Gadbad.Faults;

namespace Gadbad.Storage;

public enum ProxyMode
{
    /// <summary>Forward requests to the real API.</summary>
    Live,

    /// <summary>Forward requests, and keep the answers on the tape.</summary>
    Record,

    /// <summary>Answer from the tape. The real API can be off.</summary>
    Replay,
}

/// <summary>Everything the user has set up. Saved between runs.</summary>
public sealed record Settings
{
    public required Uri Target { get; init; }

    public ProxyMode Mode { get; init; }

    /// <summary>The master switch. When off, requests pass through untouched.</summary>
    public bool FaultsOn { get; init; } = true;

    public IReadOnlyList<FaultRule> Rules { get; init; } = [];

    /// <summary>Scenes that the user made from their own rules.</summary>
    public IReadOnlyList<Scene> Scenes { get; init; } = [];
}
