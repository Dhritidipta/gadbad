using Gadbad.Faults;

namespace Gadbad.Traffic;

public enum Outcome
{
    /// <summary>Still in flight.</summary>
    Pending,

    /// <summary>The real API's answer reached the client.</summary>
    Passed,

    /// <summary>Gadbad answered with an error status.</summary>
    Refused,

    /// <summary>Gadbad closed the connection without an answer.</summary>
    Dropped,

    /// <summary>The real API answered, and Gadbad closed the connection without passing the answer on.</summary>
    AnswerLost,

    /// <summary>Gadbad closed the connection halfway through the answer.</summary>
    CutOff,

    /// <summary>The answer came from the tape.</summary>
    Replayed,

    /// <summary>Replay was on, but the tape has no answer for this request.</summary>
    NotOnTape,

    /// <summary>The real API could not be reached, or broke off its answer.</summary>
    ApiDown,

    /// <summary>The client stopped waiting.</summary>
    ClientGone,
}

public sealed record CapturedBody(string? Text, long Length, bool Truncated)
{
    public static readonly CapturedBody Empty = new(null, 0, false);
}

/// <summary>One request and what became of it. Times are milliseconds since <see cref="StartedAt"/>.</summary>
public sealed record Exchange
{
    public long Id { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public required string Method { get; init; }

    public required string Path { get; init; }

    public string Query { get; init; } = "";

    /// <summary>The program that sent the request, taken from its User-Agent.</summary>
    public string Client { get; init; } = "";

    /// <summary>Identifies the request body, so a retry can be told apart from a different request.</summary>
    public string BodyHash { get; init; } = "";

    /// <summary>A short hash of the Idempotency-Key, so repeats can be compared. Empty when there was none.</summary>
    public string IdempotencyKeyHash { get; init; } = "";

    public IReadOnlyList<AppliedFault> Faults { get; init; } = [];

    /// <summary>When the request left for the real API. Null if it never did.</summary>
    public double? ForwardedMs { get; init; }

    /// <summary>When the real API began to answer.</summary>
    public double? AnsweredMs { get; init; }

    public double? FinishedMs { get; init; }

    public Outcome Outcome { get; init; }

    public int? Status { get; init; }

    /// <summary>What the real API answered, when the client never got to see it.</summary>
    public int? LostStatus { get; init; }

    /// <summary>Identifies the real API's answer, so two answers can be compared. Empty when it is not known in full.</summary>
    public string AnswerHash { get; init; } = "";

    public int? RetryAfterSeconds { get; init; }

    public long ResponseBytes { get; init; }

    /// <summary>True when a client would see this as a failure that may pass, so a retry could help.</summary>
    public bool IsTransientFailure =>
        Outcome is Outcome.Dropped or Outcome.AnswerLost or Outcome.CutOff or Outcome.ApiDown or Outcome.ClientGone
        || Status is 408 or 429 or >= 500;

    public bool IsFailure => IsTransientFailure || Status >= 400;

    /// <summary>True when the real API said that it carried out the request, whether or not the client heard of it.</summary>
    public bool WasCarriedOut =>
        (Outcome is Outcome.AnswerLost ? LostStatus : Outcome is Outcome.Passed or Outcome.CutOff ? Status : null) is >= 200 and < 300;
}

/// <summary>The parts of an exchange that are only needed when someone opens it.</summary>
public sealed record ExchangeDetail
{
    public IReadOnlyList<KeyValuePair<string, string>> RequestHeaders { get; init; } = [];

    public CapturedBody RequestBody { get; init; } = CapturedBody.Empty;

    public IReadOnlyList<KeyValuePair<string, string>> ResponseHeaders { get; init; } = [];

    public CapturedBody ResponseBody { get; init; } = CapturedBody.Empty;
}
