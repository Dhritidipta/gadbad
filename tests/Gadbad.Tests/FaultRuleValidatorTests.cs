using Gadbad.Faults;

namespace Gadbad.Tests;

public class FaultRuleValidatorTests
{
    [Fact]
    public void Accepts_every_built_in_rule() =>
        Assert.All(Scenes.All.SelectMany(s => s.Rules).Concat(Scenes.Starter), rule => Assert.Empty(FaultRuleValidator.Validate(rule)));

    [Fact]
    public void Names_the_field_that_is_wrong()
    {
        Assert.Contains("path", Errors(new FaultRule { Path = "orders" }));
        Assert.Contains("chance", Errors(new FaultRule { Chance = 0 }));
        Assert.Contains("maxHits", Errors(new FaultRule { MaxHits = 0 }));
        Assert.Contains("method", Errors(new FaultRule { Method = "FETCH" }));
        Assert.Contains("statusCode", Errors(new FaultRule { Fault = new() { Kind = FaultKind.Status, StatusCode = 200 } }));
        Assert.Contains("bytesPerSecond", Errors(new FaultRule { Fault = new() { Kind = FaultKind.Drip, BytesPerSecond = 0 } }));
    }

    private static IEnumerable<string> Errors(FaultRule rule) => FaultRuleValidator.Validate(rule).Keys;
}
