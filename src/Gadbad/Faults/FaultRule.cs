namespace Gadbad.Faults;

public enum FaultKind
{
    /// <summary>Hold the request before doing anything else with it.</summary>
    Delay,

    /// <summary>Answer with an error status. The real API never sees the request.</summary>
    Status,

    /// <summary>Close the connection without an answer.</summary>
    Drop,

    /// <summary>Send half of the real answer, then close the connection.</summary>
    CutOff,

    /// <summary>Send the real answer a few bytes at a time.</summary>
    Drip,

    /// <summary>Let the real API do its work, then close the connection without passing on what it answered.</summary>
    LoseAnswer,

    /// <summary>Damage the JSON in the real answer while keeping it valid JSON.</summary>
    Mangle,
}

public enum MangleStyle
{
    Nulls,
    MissingFields,
    EmptyLists,
    NumbersAsText,
}

/// <summary>What to do to a request. Only the settings that belong to <see cref="Kind"/> are read.</summary>
public sealed record FaultSettings
{
    public FaultKind Kind { get; init; }

    public int DelayMs { get; init; } = 2000;

    public int JitterMs { get; init; }

    public int StatusCode { get; init; } = 503;

    public int? RetryAfterSeconds { get; init; }

    public int BytesPerSecond { get; init; } = 200;

    public MangleStyle Mangle { get; init; }
}

/// <summary>Which requests to disturb, how often, and how.</summary>
public sealed record FaultRule
{
    public const string AnyMethod = "*";

    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public bool Enabled { get; init; } = true;

    public string Method { get; init; } = AnyMethod;

    public string Path { get; init; } = "/**";

    /// <summary>Percentage of matching requests that are disturbed.</summary>
    public int Chance { get; init; } = 100;

    /// <summary>Stop after this many hits, so an outage can end. Null means never stop.</summary>
    public int? MaxHits { get; init; }

    public FaultSettings Fault { get; init; } = new();

    /// <summary>The same rule without stray spaces, and with a name.</summary>
    public FaultRule Tidied() => this with
    {
        Name = Name.Trim() is { Length: > 0 } name ? name : "Unnamed fault",
        Method = Method.Trim().ToUpperInvariant(),
        Path = Path.Trim(),
    };
}
