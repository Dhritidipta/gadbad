using System.Text.RegularExpressions;

namespace Gadbad.Coping;

/// <summary>Turns the path of one thing into a pattern for all things of its kind.</summary>
public static partial class PathShape
{
    /// <summary>Replaces the parts that look like an id: <c>/orders/104/track</c> becomes <c>/orders/*/track</c>.</summary>
    public static string Of(string path) =>
        string.Join('/', path.Split('/').Select(part => LooksLikeId().IsMatch(part) ? "*" : part));

    /// <summary>A number, a GUID, or a long run of letters and digits that holds at least one digit.</summary>
    [GeneratedRegex(@"^(\d+|[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}|(?=.*\d)[0-9a-z]{16,})$", RegexOptions.IgnoreCase)]
    private static partial Regex LooksLikeId();
}
