using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gadbad.Faults;

/// <summary>Damages a JSON document in ways that still parse, which is where most null bugs hide.</summary>
public sealed class JsonMangler(Random random)
{
    private const double Share = 0.3;

    /// <summary>Returns the damaged document, or null when the bytes are not JSON or hold nothing to damage.</summary>
    public byte[]? Mangle(ReadOnlySpan<byte> json, MangleStyle style)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        var targets = new List<Action>();
        Collect(root, style, targets);
        if (targets.Count == 0)
        {
            return null;
        }

        // Always damage at least one spot, so a rule that fired is never invisible.
        var certain = random.Next(targets.Count);
        for (var i = 0; i < targets.Count; i++)
        {
            if (i == certain || random.NextDouble() < Share)
            {
                targets[i]();
            }
        }

        return JsonSerializer.SerializeToUtf8Bytes(root);
    }

    private static void Collect(JsonNode? node, MangleStyle style, List<Action> targets)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (name, value) in obj.ToList())
                {
                    if (DamageTo(value, style) is { } damage)
                    {
                        targets.Add(style == MangleStyle.MissingFields ? () => obj.Remove(name) : () => obj[name] = damage());
                    }

                    Collect(value, style, targets);
                }

                break;

            case JsonArray array:
                if (style == MangleStyle.EmptyLists && array.Count > 0)
                {
                    targets.Add(array.Clear);
                }

                foreach (var item in array.ToList())
                {
                    Collect(item, style, targets);
                }

                break;
        }
    }

    /// <summary>The replacement for one property value, or null when this style leaves it alone.</summary>
    private static Func<JsonNode?>? DamageTo(JsonNode? value, MangleStyle style) => style switch
    {
        MangleStyle.Nulls or MangleStyle.MissingFields when value is not null => () => null,
        MangleStyle.NumbersAsText when value?.GetValueKind() == JsonValueKind.Number => () => value.ToJsonString(),
        _ => null,
    };
}
