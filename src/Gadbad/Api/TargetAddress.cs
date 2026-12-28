using System.Diagnostics.CodeAnalysis;
using Gadbad.Proxy;

namespace Gadbad.Api;

/// <summary>Checks the address of the real API.</summary>
public static class TargetAddress
{
    public static bool TryParse(
        string? text, Addresses addresses, [NotNullWhen(true)] out Uri? target, [NotNullWhen(false)] out string? problem)
    {
        problem = null;
        if (!Uri.TryCreate(text?.Trim(), UriKind.Absolute, out target) || target.Scheme is not ("http" or "https"))
        {
            problem = "Use a full address, such as https://localhost:7241.";
        }
        else if (target.Query.Length > 0 || target.Fragment.Length > 0 || target.UserInfo.Length > 0)
        {
            problem = "Leave out the query, fragment and password.";
        }
        else if (ApiClient.IsThisComputer(target.Host) && (IsPortOf(addresses.Proxy, target) || IsPortOf(addresses.Dashboard, target)))
        {
            problem = "That is Gadbad itself. Use the address of your API.";
        }

        return problem is null;
    }

    private static bool IsPortOf(string address, Uri target) => new Uri(address).Port == target.Port;
}
