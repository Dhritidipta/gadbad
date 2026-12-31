using System.Text.Json;
using System.Text.Json.Serialization;
using Gadbad.Storage;

namespace Gadbad.Faults;

/// <summary>Faults kept in a file beside the code they test, so that a team and its builds share them.</summary>
public static class FaultRuleFile
{
    /// <summary>A misspelt field would otherwise be skipped, and the fault would do something else than it says.</summary>
    private static readonly JsonSerializerOptions Strict = new(DataFolder.Json) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    /// <exception cref="ArgumentException">The file is missing or wrong. The message says how.</exception>
    public static IReadOnlyList<FaultRule> Read(string path)
    {
        List<FaultRule>? rules;
        try
        {
            using var stream = File.OpenRead(path);
            rules = JsonSerializer.Deserialize<List<FaultRule>>(stream, Strict);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new ArgumentException($"Could not read {path}: {error.Message}", error);
        }

        if (rules is null or [])
        {
            throw new ArgumentException($"There are no faults in {path}.");
        }

        rules = rules.ConvertAll(rule => rule.Tidied());
        foreach (var rule in rules)
        {
            if (FaultRuleValidator.Validate(rule).Values.FirstOrDefault() is [var problem, ..])
            {
                throw new ArgumentException($"In {path}, \"{rule.Name}\": {problem}");
            }
        }

        return rules;
    }
}
