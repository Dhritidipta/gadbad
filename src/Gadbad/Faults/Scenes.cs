namespace Gadbad.Faults;

/// <summary>A named set of rules that can be added in one click.</summary>
public sealed record Scene(string Id, string Name, string Description, IReadOnlyList<FaultRule> Rules)
{
    /// <summary>True for a scene that the user made, which can be deleted.</summary>
    public bool IsOwn { get; init; }
}

public static class Scenes
{
    public static readonly IReadOnlyList<Scene> All =
    [
        new("hotel-wifi", "Hotel Wi-Fi", "Everything is slow, and one request in ten vanishes.",
        [
            Rule("Slow air", new() { Kind = FaultKind.Delay, DelayMs = 900, JitterMs = 700 }),
            Rule("Lost signal", new() { Kind = FaultKind.Drop }, chance: 10),
        ]),
        new("deploy", "Deploy in progress", "The next 6 requests get a 503 and are told to wait 2 seconds.",
        [
            Rule("Server restarting", new() { Kind = FaultKind.Status, StatusCode = 503, RetryAfterSeconds = 2 }, maxHits: 6),
        ]),
        new("rate-limit", "Rate limited", "Four requests in ten are refused with a 429.",
        [
            Rule("Too many requests", new() { Kind = FaultKind.Status, StatusCode = 429, RetryAfterSeconds = 3 }, chance: 40),
        ]),
        new("lost-receipt", "Lost receipt", "The API does the work, but half of its answers to writes get lost.",
        [
            Rule("Order placed, receipt lost", new() { Kind = FaultKind.LoseAnswer }, method: "POST", chance: 50),
            Rule("Change saved, answer lost", new() { Kind = FaultKind.LoseAnswer }, method: "PATCH", chance: 50),
        ]),
        new("sleepy-database", "Sleepy database", "Reads crawl, and some writes fail after a long wait.",
        [
            Rule("Slow query", new() { Kind = FaultKind.Delay, DelayMs = 4000, JitterMs = 1500 }, method: "GET", chance: 50),
            Rule("Lock wait", new() { Kind = FaultKind.Delay, DelayMs = 3000 }, method: "POST", chance: 40),
            Rule("Deadlock victim", new() { Kind = FaultKind.Status, StatusCode = 500 }, method: "POST", chance: 40),
        ]),
        new("careless-release", "Careless release", "The API answers 200, but fields have gone null.",
        [
            Rule("Unexpected nulls", new() { Kind = FaultKind.Mangle, Mangle = MangleStyle.Nulls }, method: "GET", chance: 50),
        ]),
    ];

    /// <summary>Rules for the first run, chosen so that the sample shop has something to show.</summary>
    public static readonly IReadOnlyList<FaultRule> Starter =
    [
        Rule("Kitchen is slow", new() { Kind = FaultKind.Delay, DelayMs = 1200, JitterMs = 600 }, method: "GET", path: "/menu/**", chance: 40),
        Rule("Payments are down", new() { Kind = FaultKind.Status, StatusCode = 503, RetryAfterSeconds = 2 }, method: "POST", path: "/orders", chance: 35),
        Rule("Receipt got lost", new() { Kind = FaultKind.LoseAnswer }, method: "POST", path: "/orders", chance: 35),
        Rule("Rider lost signal", new() { Kind = FaultKind.Drop }, method: "GET", path: "/orders/*/track", chance: 35),
    ];

    private static FaultRule Rule(
        string name, FaultSettings fault, string method = FaultRule.AnyMethod, string path = "/**", int chance = 100, int? maxHits = null) =>
        new() { Name = name, Fault = fault, Method = method, Path = path, Chance = chance, MaxHits = maxHits };
}
