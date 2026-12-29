using Gadbad.Traffic;

namespace Gadbad.Coping;

/// <summary>
/// Reads the traffic for failures and judges how the client reacted: whether it retried, how long it paused,
/// and whether the retry was safe. It knows only what a proxy can see, so two separate requests that look the
/// same count as a retry.
/// </summary>
public static class CopingAnalyst
{
    /// <summary>A repeat after this long is a new request, not a retry.</summary>
    public static readonly TimeSpan RetryWindow = TimeSpan.FromSeconds(60);

    /// <summary>A client that has been quiet for this long has given up.</summary>
    public static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(10);

    private const double SlowMs = 10_000;
    private const double TooSoonMs = 100;
    private const int ManyAttempts = 6;

    public static IReadOnlyList<Incident> FindIncidents(IEnumerable<Exchange> traffic, DateTimeOffset now) =>
        [.. GroupAttempts(traffic).Where(IsWorthReporting).Select(attempts => Judge(attempts, now)).OrderByDescending(i => i.Id)];

    private static List<List<Exchange>> GroupAttempts(IEnumerable<Exchange> traffic)
    {
        var groups = new List<List<Exchange>>();
        var open = new Dictionary<(string, string, string, string, string), List<Exchange>>();

        foreach (var exchange in traffic.Where(IsRelevant).OrderBy(e => e.StartedAt).ThenBy(e => e.Id))
        {
            var key = (exchange.Client, exchange.Method, exchange.Path, exchange.Query, exchange.BodyHash);
            if (open.TryGetValue(key, out var attempts))
            {
                var pause = exchange.StartedAt - FinishOf(attempts[^1]);
                if (pause < TimeSpan.Zero)
                {
                    continue; // Sent while the last one was still in flight, so not a reaction to it.
                }

                if (attempts[^1].IsFailure && pause <= RetryWindow)
                {
                    attempts.Add(exchange);
                    continue;
                }

                open.Remove(key);
            }

            if (exchange.IsFailure || IsSlowOnPurpose(exchange))
            {
                attempts = [exchange];
                groups.Add(attempts);
                open[key] = attempts;
            }
        }

        return groups;
    }

    /// <summary>A preflight is the browser's own request, and a gap in the tape is Gadbad's own failure.</summary>
    public static bool IsRelevant(Exchange exchange) =>
        !HttpMethods.IsOptions(exchange.Method) && exchange.Outcome != Outcome.NotOnTape;

    /// <summary>A lone 400 or 404 is an ordinary answer. It is only interesting when the client repeats it.</summary>
    private static bool IsWorthReporting(List<Exchange> attempts) =>
        attempts.Count > 1 || attempts[0].IsTransientFailure || IsSlowOnPurpose(attempts[0]);

    private static Incident Judge(List<Exchange> attempts, DateTimeOffset now)
    {
        var first = attempts[0];
        var last = attempts[^1];
        var inFlight = last.Outcome == Outcome.Pending;
        var stillWatching = inFlight || (last.IsFailure && now - FinishOf(last) < QuietPeriod);
        var findings = new List<Finding>();

        findings.AddRange(JudgeWaiting(attempts));
        findings.AddRange(attempts.Count > 1 ? JudgeRetries(attempts) : JudgeSingleAttempt(first, stillWatching));

        if (!last.IsFailure && !inFlight && attempts.Count > 1)
        {
            findings.Add(new Finding(Verdict.Good, $"Recovered on attempt {attempts.Count}."));
        }

        if (stillWatching)
        {
            findings.Add(new Finding(Verdict.Watching, "Watching for another attempt."));
        }

        var verdict = findings.Max(f => f.Verdict);
        var headline = (last.IsFailure, stillWatching, attempts.Count) switch
        {
            (_, true, _) => "Still going",
            (false, _, 1) => "Waited it out",
            (false, _, _) => verdict switch
            {
                Verdict.Bad => "Recovered, but badly",
                Verdict.Shaky => "Recovered, with a weak spot",
                _ => "Recovered well",
            },
            (true, _, 1) => "Gave up at once",
            _ => $"Gave up after {attempts.Count} attempts",
        };

        return new Incident(
            first.Id, first.Client, first.Method, first.Path, verdict, headline,
            [.. findings.OrderByDescending(f => f.Verdict)], attempts);
    }

    private static IEnumerable<Finding> JudgeWaiting(List<Exchange> attempts)
    {
        if (attempts.Find(e => e.Outcome == Outcome.ClientGone) is { } timedOut)
        {
            yield return new Finding(Verdict.Good, $"Has a timeout: it stopped waiting after {Duration(timedOut.FinishedMs ?? 0)}.");
        }

        if (attempts.Find(IsSlowOnPurpose) is { Outcome: not Outcome.ClientGone } slow)
        {
            yield return new Finding(Verdict.Shaky, $"Waited {Duration(slow.FinishedMs ?? 0)} for one answer. A shorter timeout would free it to try again.");
        }
    }

    private static IEnumerable<Finding> JudgeSingleAttempt(Exchange attempt, bool stillWatching)
    {
        if (stillWatching || !attempt.IsFailure)
        {
            yield break;
        }

        yield return CanRepeatWork(attempt) && attempt.IdempotencyKeyHash.Length == 0
            ? new Finding(Verdict.Good, $"Did not repeat a {attempt.Method} that has no Idempotency-Key. A repeat could have done the work twice.")
            : new Finding(Verdict.Shaky, "Never tried again. This kind of failure often passes, and a repeat was safe.");
    }

    private static IEnumerable<Finding> JudgeRetries(List<Exchange> attempts)
    {
        var first = attempts[0];
        var pauses = attempts.Zip(attempts.Skip(1), (a, b) => (b.StartedAt - FinishOf(a)).TotalMilliseconds).ToList();
        var failures = attempts.Take(attempts.Count - 1).ToList();

        if (failures.Find(e => !e.IsTransientFailure) is { } hopeless)
        {
            yield return new Finding(Verdict.Shaky, $"Repeated a request that got a {hopeless.Status}. The same request will get the same answer.");
        }

        if (CanRepeatWork(first) && JudgeRepeatedWork(attempts, failures) is { } repeated)
        {
            yield return repeated;
        }

        foreach (var finding in JudgeRetryAfter(failures, pauses).Concat(JudgePauses(attempts, pauses)))
        {
            yield return finding;
        }
    }

    /// <summary>
    /// Asks whether the API could tell that the attempts were one and the same. It knows for certain when the API
    /// carried out more than one of them, because the first answer was then lost on the way.
    /// </summary>
    private static Finding? JudgeRepeatedWork(List<Exchange> attempts, List<Exchange> failures)
    {
        var first = attempts[0];
        var carriedOut = attempts.FindAll(e => e.WasCarriedOut);
        var keys = attempts.Select(e => e.IdempotencyKeyHash).Distinct().ToList();

        if (keys is [{ Length: > 0 }])
        {
            return carriedOut.Count > 1 ? JudgeAnswersToOneKey(carriedOut) : null;
        }

        var how = keys.Contains("") ? "without an Idempotency-Key" : "with a new Idempotency-Key each time";
        if (carriedOut.Count > 1)
        {
            return new Finding(
                Verdict.Bad, $"Repeated a {first.Method} {how} after its answer was lost. The API did the work {Times(carriedOut.Count)}.");
        }

        // A 429 or 503 usually means that the work never began. Anything else leaves it unknown.
        return failures.TrueForAll(e => e.Status is 429 or 503)
            ? new Finding(Verdict.Shaky, $"Repeated a {first.Method} {how}. Probably harmless after a {failures[0].Status}, but not certain.")
            : new Finding(Verdict.Bad, $"Repeated a {first.Method} {how}. If the first one got through, the work was done twice.");
    }

    /// <summary>An API that honours the key answers a repeat with what it answered before. Null when the answers can't be compared.</summary>
    private static Finding? JudgeAnswersToOneKey(List<Exchange> carriedOut)
    {
        if (carriedOut.Exists(e => e.AnswerHash.Length == 0))
        {
            return null;
        }

        return carriedOut.DistinctBy(e => e.AnswerHash).Count() == 1
            ? new Finding(Verdict.Good, "Its Idempotency-Key worked: the API gave the repeat the same answer.")
            : new Finding(Verdict.Shaky, "The API gave two answers to one Idempotency-Key. Check that it did the work only once.");
    }

    private static string Times(int count) => count == 2 ? "twice" : $"{count} times";

    private static IEnumerable<Finding> JudgeRetryAfter(List<Exchange> failures, List<double> pauses)
    {
        var asked = failures.Zip(pauses, (e, pause) => (e.RetryAfterSeconds, Pause: pause)).Where(x => x.RetryAfterSeconds > 0).ToList();
        if (asked.Count == 0)
        {
            yield break;
        }

        var ignored = asked.FindIndex(x => x.Pause < x.RetryAfterSeconds * 1000 * 0.95);
        yield return ignored < 0
            ? new Finding(Verdict.Good, "Waited as long as Retry-After asked.")
            : new Finding(Verdict.Bad, $"Was told to wait {asked[ignored].RetryAfterSeconds} s, and came back after {Duration(asked[ignored].Pause)}.");
    }

    private static IEnumerable<Finding> JudgePauses(List<Exchange> attempts, List<double> pauses)
    {
        var shortest = pauses.Min();
        var wasToldToWait = attempts.Exists(e => e.RetryAfterSeconds > 0);
        if (shortest < TooSoonMs && !wasToldToWait)
        {
            yield return new Finding(Verdict.Bad, $"Retried after {Duration(shortest)}. A struggling API needs a pause.");
        }

        if (attempts.Count >= ManyAttempts)
        {
            var span = (attempts[^1].StartedAt - attempts[0].StartedAt).TotalMilliseconds;
            yield return new Finding(
                span < QuietPeriod.TotalMilliseconds ? Verdict.Bad : Verdict.Shaky,
                $"Sent {attempts.Count} attempts in {Duration(span)}. A limit of 3 to 5 is kinder.");
        }

        // When the API said how long to wait, the length of the pause was not the client's choice.
        if (pauses.Count < 2 || shortest < TooSoonMs || wasToldToWait)
        {
            yield break;
        }

        var steps = pauses.Zip(pauses.Skip(1)).ToList();
        if (steps.TrueForAll(s => s.Second > s.First * 1.2))
        {
            yield return new Finding(Verdict.Good, $"Backed off: its pauses grew from {Duration(pauses[0])} to {Duration(pauses[^1])}.");
        }
        else if (pauses.Max() < shortest * 1.15)
        {
            yield return new Finding(Verdict.Shaky, $"Paused about {Duration(shortest)} every time. Longer, uneven pauses stop many clients from retrying in step.");
        }
    }

    /// <summary>The other methods promise that a repeat changes nothing more.</summary>
    private static bool CanRepeatWork(Exchange exchange) => HttpMethods.IsPost(exchange.Method) || HttpMethods.IsPatch(exchange.Method);

    private static bool IsSlowOnPurpose(Exchange exchange) =>
        exchange.Faults.Count > 0 && exchange.FinishedMs >= SlowMs && exchange.Status != StatusCodes.Status101SwitchingProtocols;

    private static DateTimeOffset FinishOf(Exchange exchange) =>
        exchange.FinishedMs is { } ms ? exchange.StartedAt.AddMilliseconds(ms) : DateTimeOffset.MaxValue;

    private static string Duration(double ms) => ms < 1000 ? $"{Math.Max(1, ms):0} ms" : FormattableString.Invariant($"{ms / 1000:0.0} s");
}
