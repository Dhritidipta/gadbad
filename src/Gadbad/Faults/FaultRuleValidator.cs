namespace Gadbad.Faults;

public static class FaultRuleValidator
{
    private static readonly string[] Methods =
        [FaultRule.AnyMethod, "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"];

    /// <summary>Returns the problems with a rule by field name. Empty when the rule is valid.</summary>
    public static Dictionary<string, string[]> Validate(FaultRule rule)
    {
        var errors = new Dictionary<string, string[]>();
        var fault = rule.Fault;

        Require(rule.Name.Length <= 80, "name", "Keep the name under 80 characters.");
        Require(Methods.Contains(rule.Method), "method", "Choose a standard HTTP method, or * for any.");
        Require(rule.Path.StartsWith('/') && rule.Path.Length <= 300, "path", "Start the path with /, for example /api/orders/**.");
        Require(rule.Chance is >= 1 and <= 100, "chance", "Use a chance from 1 to 100.");
        Require(rule.MaxHits is null or >= 1, "maxHits", "Use 1 or more hits, or leave it empty.");
        Require(Enum.IsDefined(fault.Kind), "kind", "Choose a kind of fault.");

        switch (fault.Kind)
        {
            case FaultKind.Delay:
                Require(fault.DelayMs is >= 0 and <= 300_000, "delayMs", "Use a delay from 0 to 300000 ms.");
                Require(fault.JitterMs is >= 0 and <= 300_000, "jitterMs", "Use a variation from 0 to 300000 ms.");
                break;
            case FaultKind.Status:
                Require(fault.StatusCode is >= 400 and <= 599, "statusCode", "Use a status from 400 to 599.");
                Require(fault.RetryAfterSeconds is null or (>= 0 and <= 3600), "retryAfterSeconds", "Use 0 to 3600 seconds, or leave it empty.");
                break;
            case FaultKind.Drip:
                Require(fault.BytesPerSecond is >= 10 and <= 1_000_000, "bytesPerSecond", "Use 10 to 1000000 bytes per second.");
                break;
            case FaultKind.Mangle:
                Require(Enum.IsDefined(fault.Mangle), "mangle", "Choose how to damage the JSON.");
                break;
        }

        return errors;

        void Require(bool ok, string field, string message)
        {
            if (!ok)
            {
                errors[field] = [message];
            }
        }
    }
}
