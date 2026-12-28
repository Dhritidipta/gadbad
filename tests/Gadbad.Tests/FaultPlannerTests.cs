using Gadbad.Faults;

namespace Gadbad.Tests;

public class FaultPlannerTests
{
    private readonly FaultPlanner _planner = new(new Random(1));

    [Fact]
    public void Adds_delays_together()
    {
        var plan = _planner.Plan([Delay("a", 100), Delay("b", 250)], "GET", "/x");

        Assert.Equal(350, plan.DelayMs);
        Assert.Equal(["a", "b"], plan.Applied.Select(f => f.RuleId));
    }

    [Fact]
    public void Stops_at_the_first_rule_that_ends_the_request()
    {
        var plan = _planner.Plan([Rule("status", FaultKind.Status), Rule("drop", FaultKind.Drop)], "GET", "/x");

        Assert.NotNull(plan.Status);
        Assert.False(plan.Drop);
        Assert.False(_planner.Hits().ContainsKey("drop"));
    }

    [Fact]
    public void Skips_rules_that_are_off_or_for_something_else()
    {
        FaultRule[] rules =
        [
            Rule("off", FaultKind.Drop) with { Enabled = false },
            Rule("post", FaultKind.Drop) with { Method = "POST" },
            Rule("path", FaultKind.Drop) with { Path = "/other" },
        ];

        Assert.Empty(_planner.Plan(rules, "GET", "/x").Applied);
    }

    [Fact]
    public void Stops_after_the_allowed_number_of_hits_until_reset()
    {
        FaultRule[] rules = [Rule("a", FaultKind.Drop) with { MaxHits = 2 }];

        Assert.Equal([true, true, false], Enumerable.Range(0, 3).Select(_ => _planner.Plan(rules, "GET", "/x").Drop));

        _planner.ResetHits("a");
        Assert.True(_planner.Plan(rules, "GET", "/x").Drop);
    }

    [Fact]
    public void Strikes_about_as_often_as_asked()
    {
        FaultRule[] rules = [Rule("a", FaultKind.Drop) with { Chance = 30 }];

        var hits = Enumerable.Range(0, 5000).Count(_ => _planner.Plan(rules, "GET", "/x").Drop);

        Assert.InRange(hits, 1350, 1650);
    }

    [Fact]
    public void Leaves_a_preflight_alone_unless_asked_for_by_name()
    {
        Assert.False(_planner.Plan([Rule("any", FaultKind.Drop)], "OPTIONS", "/x").Drop);
        Assert.True(_planner.Plan([Rule("named", FaultKind.Drop) with { Method = "OPTIONS" }], "OPTIONS", "/x").Drop);
    }

    [Fact]
    public void Never_plans_a_negative_delay()
    {
        var rule = Rule("a", FaultKind.Delay) with { Fault = new() { Kind = FaultKind.Delay, DelayMs = 10, JitterMs = 500 } };

        Assert.All(Enumerable.Range(0, 200), _ => Assert.InRange(_planner.Plan([rule], "GET", "/x").DelayMs, 0, 510));
    }

    private static FaultRule Rule(string id, FaultKind kind) => new() { Id = id, Fault = new() { Kind = kind } };

    private static FaultRule Delay(string id, int ms) => new() { Id = id, Fault = new() { Kind = FaultKind.Delay, DelayMs = ms } };
}
