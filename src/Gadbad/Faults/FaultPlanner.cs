namespace Gadbad.Faults;

/// <summary>Decides what goes wrong with each request, and counts how often each rule has struck.</summary>
public sealed class FaultPlanner(Random random)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, int> _hits = [];
    private readonly Dictionary<string, PathPattern> _patterns = [];

    /// <summary>
    /// Rules apply from top to bottom. Delays add up. An error status, a dropped connection or a lost
    /// answer ends the request, so rules below it are not reached.
    /// </summary>
    public FaultPlan Plan(IEnumerable<FaultRule> rules, string method, string path)
    {
        lock (_lock)
        {
            var applied = new List<AppliedFault>();
            var plan = FaultPlan.Nothing;

            foreach (var rule in rules)
            {
                if (!Strikes(rule, method, path))
                {
                    continue;
                }

                _hits[rule.Id] = _hits.GetValueOrDefault(rule.Id) + 1;
                applied.Add(new AppliedFault(rule.Id, rule.Name, rule.Fault.Kind));
                plan = Add(plan, rule.Fault);

                if (plan.Drop || plan.LoseAnswer || plan.Status is not null)
                {
                    break;
                }
            }

            return plan with { Applied = applied };
        }
    }

    public IReadOnlyDictionary<string, int> Hits()
    {
        lock (_lock)
        {
            return new Dictionary<string, int>(_hits);
        }
    }

    public void ResetHits(string? ruleId = null)
    {
        lock (_lock)
        {
            if (ruleId is null)
            {
                _hits.Clear();
            }
            else
            {
                _hits.Remove(ruleId);
            }
        }
    }

    private bool Strikes(FaultRule rule, string method, string path)
    {
        if (!rule.Enabled || !MethodMatches(rule, method) || !PatternFor(rule.Path).Matches(path))
        {
            return false;
        }

        if (_hits.GetValueOrDefault(rule.Id) >= (rule.MaxHits ?? int.MaxValue))
        {
            return false;
        }

        return rule.Chance >= 100 || random.Next(100) < rule.Chance;
    }

    /// <summary>
    /// "Any method" leaves out OPTIONS. Failing a browser's CORS preflight hides the real fault behind a
    /// CORS error, so a preflight is only disturbed when a rule asks for OPTIONS by name.
    /// </summary>
    private static bool MethodMatches(FaultRule rule, string method) =>
        rule.Method == FaultRule.AnyMethod
            ? !HttpMethods.IsOptions(method)
            : string.Equals(rule.Method, method, StringComparison.OrdinalIgnoreCase);

    private PathPattern PatternFor(string path)
    {
        if (!_patterns.TryGetValue(path, out var pattern))
        {
            _patterns[path] = pattern = new PathPattern(path);
        }

        return pattern;
    }

    private FaultPlan Add(FaultPlan plan, FaultSettings fault) => fault.Kind switch
    {
        FaultKind.Delay => plan with { DelayMs = plan.DelayMs + DelayFor(fault) },
        FaultKind.Status => plan with { Status = fault },
        FaultKind.Drop => plan with { Drop = true },
        FaultKind.LoseAnswer => plan with { LoseAnswer = true },
        FaultKind.CutOff => plan with { CutOff = true },
        FaultKind.Drip => plan with { BytesPerSecond = Math.Min(plan.BytesPerSecond ?? int.MaxValue, fault.BytesPerSecond) },
        FaultKind.Mangle => plan with { Mangle = fault.Mangle },
        _ => plan,
    };

    private int DelayFor(FaultSettings fault) =>
        Math.Max(0, fault.DelayMs + random.Next(-fault.JitterMs, fault.JitterMs + 1));
}
