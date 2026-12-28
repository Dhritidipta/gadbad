using System.Text;
using System.Text.RegularExpressions;

namespace Gadbad.Faults;

/// <summary>
/// Matches request paths. <c>*</c> stands for anything within one segment, <c>**</c> for anything at all,
/// and a trailing <c>/**</c> also matches the path before it.
/// </summary>
public sealed class PathPattern
{
    private readonly Regex _regex;

    public PathPattern(string pattern) => _regex = new Regex(
        ToRegex(pattern),
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public bool Matches(string path) => _regex.IsMatch(path);

    private static string ToRegex(string pattern)
    {
        const string trailing = "/**";
        var includesParent = pattern.EndsWith(trailing, StringComparison.Ordinal);
        var body = includesParent ? pattern[..^trailing.Length] : pattern;

        var regex = new StringBuilder("^");
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] != '*')
            {
                regex.Append(Regex.Escape(body[i].ToString()));
            }
            else if (i + 1 < body.Length && body[i + 1] == '*')
            {
                regex.Append(".*");
                i++;
            }
            else
            {
                regex.Append("[^/]*");
            }
        }

        return regex.Append(includesParent ? "(/.*)?$" : "$").ToString();
    }
}
