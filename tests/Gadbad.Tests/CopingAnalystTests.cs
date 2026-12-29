using Gadbad.Coping;
using Gadbad.Faults;
using Gadbad.Traffic;

namespace Gadbad.Tests;

public class CopingAnalystTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);
    private long _id;

    [Fact]
    public void Ignores_traffic_without_failures() =>
        Assert.Empty(Analyse(At(0, 200), At(5000, 404), At(9000, 404) with { Outcome = Outcome.NotOnTape }, At(9001, 404) with { Outcome = Outcome.NotOnTape }));

    [Fact]
    public void Praises_growing_pauses()
    {
        var incident = Assert.Single(Analyse(At(0, 500), At(300, 500), At(900, 500), At(2200, 200)));

        Assert.Equal(Verdict.Good, incident.Verdict);
        Assert.Equal("Recovered well", incident.Headline);
        Assert.Contains(incident.Findings, f => f.Text.StartsWith("Backed off", StringComparison.Ordinal));
    }

    [Fact]
    public void Scolds_a_retry_without_a_pause()
    {
        var incident = Assert.Single(Analyse(At(0, 500), At(12, 200)));

        Assert.Equal(Verdict.Bad, incident.Verdict);
        Assert.Equal("Recovered, but badly", incident.Headline);
    }

    [Fact]
    public void Scolds_ignoring_retry_after()
    {
        var incident = Assert.Single(Analyse(At(0, 503) with { RetryAfterSeconds = 5 }, At(1000, 200)));

        Assert.Contains(incident.Findings, f => f.Verdict == Verdict.Bad && f.Text.Contains("told to wait 5 s", StringComparison.Ordinal));
    }

    [Fact]
    public void Praises_heeding_retry_after()
    {
        var incident = Assert.Single(Analyse(
            At(0, 503) with { RetryAfterSeconds = 2 }, At(2100, 503) with { RetryAfterSeconds = 2 }, At(4200, 200)));

        Assert.Equal(Verdict.Good, incident.Verdict);
    }

    [Fact]
    public void Warns_about_equal_pauses()
    {
        var incident = Assert.Single(Analyse(At(0, 500), At(1010, 500), At(2020, 500), At(3030, 200)));

        Assert.Equal(Verdict.Shaky, incident.Verdict);
    }

    [Fact]
    public void Calls_many_quick_attempts_bad()
    {
        var incident = Assert.Single(Analyse([.. Enumerable.Range(0, 7).Select(i => At(i * 200, 500))]));

        Assert.Equal(Verdict.Bad, incident.Verdict);
        Assert.Equal("Gave up after 7 attempts", incident.Headline);
    }

    [Theory]
    [InlineData(500, false, Verdict.Bad)]
    [InlineData(503, false, Verdict.Shaky)]
    [InlineData(500, true, Verdict.Good)]
    public void Judges_a_repeated_post_by_its_idempotency_key(int status, bool hasKey, Verdict expected)
    {
        Exchange Post(double ms, int code) => At(ms, code) with { Method = "POST", IdempotencyKeyHash = hasKey ? "k" : "" };

        Assert.Equal(expected, Assert.Single(Analyse(Post(0, status), Post(500, 201))).Verdict);
    }

    [Theory]
    [InlineData("", "", "x", Verdict.Bad, "Repeated a POST without an Idempotency-Key after its answer was lost. The API did the work twice.")]
    [InlineData("a", "b", "x", Verdict.Bad, "Repeated a POST with a new Idempotency-Key each time after its answer was lost. The API did the work twice.")]
    [InlineData("a", "a", "x", Verdict.Good, "Its Idempotency-Key worked: the API gave the repeat the same answer.")]
    [InlineData("a", "a", "y", Verdict.Shaky, "The API gave two answers to one Idempotency-Key. Check that it did the work only once.")]
    public void Judges_a_repeat_after_a_lost_answer(string firstKey, string secondKey, string secondAnswer, Verdict verdict, string text)
    {
        var lost = At(0, null) with { Method = "POST", Outcome = Outcome.AnswerLost, LostStatus = 201, IdempotencyKeyHash = firstKey, AnswerHash = "x" };
        var repeat = At(500, 201) with { Method = "POST", IdempotencyKeyHash = secondKey, AnswerHash = secondAnswer };

        Assert.Contains(new Finding(verdict, text), Assert.Single(Analyse(lost, repeat)).Findings);
    }

    [Fact]
    public void Does_not_claim_double_work_when_the_api_refused_the_first_one()
    {
        var lost = At(0, null) with { Method = "POST", Outcome = Outcome.AnswerLost, LostStatus = 422 };

        Assert.DoesNotContain(Assert.Single(Analyse(lost, At(500, 201) with { Method = "POST" })).Findings, f => f.Text.Contains("The API did", StringComparison.Ordinal));
    }

    [Fact]
    public void Accepts_not_repeating_an_unsafe_post() =>
        Assert.Equal(Verdict.Good, Assert.Single(Analyse(At(0, 500) with { Method = "POST" })).Verdict);

    [Fact]
    public void Suggests_a_retry_after_a_single_failed_get()
    {
        var incident = Assert.Single(Analyse(At(0, 500)));

        Assert.Equal(Verdict.Shaky, incident.Verdict);
        Assert.Equal("Gave up at once", incident.Headline);
    }

    [Fact]
    public void Waits_before_deciding_that_a_client_gave_up()
    {
        var incidents = CopingAnalyst.FindIncidents([At(0, 500)], Start.AddSeconds(3));

        Assert.Equal(Verdict.Watching, Assert.Single(incidents).Verdict);
    }

    [Fact]
    public void Questions_repeating_a_bad_request() =>
        Assert.Contains(Assert.Single(Analyse(At(0, 400), At(500, 400))).Findings, f => f.Text.Contains("got a 400", StringComparison.Ordinal));

    [Fact]
    public void Notices_a_timeout()
    {
        var incident = Assert.Single(Analyse(At(0, null) with { Outcome = Outcome.ClientGone, FinishedMs = 1500 }, At(2000, 200)));

        Assert.Contains(incident.Findings, f => f.Text == "Has a timeout: it stopped waiting after 1.5 s.");
    }

    [Fact]
    public void Notices_a_missing_timeout()
    {
        var slow = At(0, 200) with { FinishedMs = 14_000, Faults = [new AppliedFault("a", "Slow", FaultKind.Delay)] };

        var incident = Assert.Single(Analyse(slow));

        Assert.Equal("Waited it out", incident.Headline);
        Assert.Equal(Verdict.Shaky, incident.Verdict);
    }

    [Fact]
    public void Keeps_different_requests_and_clients_apart()
    {
        var incidents = Analyse(
            At(0, 500), At(500, 500) with { Client = "other" }, At(600, 500) with { Path = "/b" }, At(700, 500) with { BodyHash = "x" });

        Assert.Equal(4, incidents.Count);
        Assert.All(incidents, i => Assert.Single(i.Attempts));
    }

    [Fact]
    public void Does_not_take_a_parallel_request_for_a_retry()
    {
        var incident = Assert.Single(Analyse(At(0, 500) with { FinishedMs = 300 }, At(100, 200)));

        Assert.Single(incident.Attempts);
    }

    [Fact]
    public void Starts_afresh_after_a_long_silence() =>
        Assert.Equal(2, Analyse(At(0, 500), At(90_000, 500)).Count);

    private static IReadOnlyList<Incident> Analyse(params Exchange[] traffic) =>
        CopingAnalyst.FindIncidents(traffic, Start.AddHours(1));

    private Exchange At(double ms, int? status) => new()
    {
        Id = ++_id,
        StartedAt = Start.AddMilliseconds(ms),
        FinishedMs = 0,
        Method = "GET",
        Path = "/a",
        Client = "app",
        Status = status,
        Outcome = Outcome.Passed,
    };
}
