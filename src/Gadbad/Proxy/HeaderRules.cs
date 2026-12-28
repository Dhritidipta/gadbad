using Microsoft.Extensions.Primitives;

namespace Gadbad.Proxy;

using HeaderList = IReadOnlyList<KeyValuePair<string, string>>;

/// <summary>Decides which headers travel on, and which are changed on the way.</summary>
public static class HeaderRules
{
    /// <summary>These describe a single connection, so a proxy must not pass them on (RFC 9110, section 7.6.1).</summary>
    private static readonly HashSet<string> HopByHop = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization", "Proxy-Connection",
        "TE", "Trailer", "Transfer-Encoding", "Upgrade",
    };

    private static readonly HashSet<string> Secret = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Cookie", "Set-Cookie", "Proxy-Authorization", "X-Api-Key", "Api-Key", "X-Auth-Token", "X-CSRF-Token",
    };

    public static HeaderList Flatten(IEnumerable<KeyValuePair<string, StringValues>> headers) =>
        [.. headers.SelectMany(h => h.Value.Select(v => KeyValuePair.Create(h.Key, v ?? "")))];

    public static HeaderList Flatten(IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers) =>
        [.. headers.SelectMany(h => h.Value.Select(v => KeyValuePair.Create(h.Key, v)))];

    /// <summary>
    /// Copies request headers for the real API. Compression is left out, so that answers can be shown and mangled.
    /// </summary>
    public static void CopyTo(HttpRequestMessage message, HeaderList headers)
    {
        var skipped = NamedByConnection(headers);
        foreach (var (name, value) in headers)
        {
            if (HopByHop.Contains(name) || skipped.Contains(name) || Is(name, "Host") || Is(name, "Accept-Encoding") || Is(name, "Content-Length") || Is(name, "Expect"))
            {
                continue;
            }

            if (!message.Headers.TryAddWithoutValidation(name, value))
            {
                message.Content?.Headers.TryAddWithoutValidation(name, value);
            }
        }
    }

    /// <summary>Keeps the headers that a WebSocket handshake doesn't write by itself.</summary>
    public static HeaderList ForWebSocket(HeaderList headers)
    {
        var skipped = NamedByConnection(headers);
        return
        [
            .. headers.Where(h => !HopByHop.Contains(h.Key) && !skipped.Contains(h.Key) && !Is(h.Key, "Host")
                && !h.Key.StartsWith("Sec-WebSocket-", StringComparison.OrdinalIgnoreCase)),
        ];
    }

    /// <summary>Keeps the response headers that may travel on, and points redirects back at the proxy.</summary>
    public static HeaderList ForClient(HeaderList headers, Uri target, string proxyOrigin)
    {
        var skipped = NamedByConnection(headers);
        var targetOrigin = target.GetLeftPart(UriPartial.Authority);

        return
        [
            .. headers
                .Where(h => !HopByHop.Contains(h.Key) && !skipped.Contains(h.Key))
                .Select(h => Is(h.Key, "Location") && IsWithin(h.Value, targetOrigin)
                    ? KeyValuePair.Create(h.Key, proxyOrigin + h.Value[targetOrigin.Length..])
                    : h),
        ];
    }

    public static HeaderList HideSecrets(HeaderList headers) =>
        [.. headers.Select(h => Secret.Contains(h.Key) ? KeyValuePair.Create(h.Key, "(hidden)") : h)];

    public static HeaderList Without(HeaderList headers, params ReadOnlySpan<string> names)
    {
        var unwanted = new HashSet<string>(names.ToArray(), StringComparer.OrdinalIgnoreCase);
        return [.. headers.Where(h => !unwanted.Contains(h.Key))];
    }

    public static string? Find(HeaderList headers, string name) =>
        headers.Where(h => Is(h.Key, name)).Select(h => h.Value).FirstOrDefault();

    private static bool IsWithin(string location, string origin) =>
        location.StartsWith(origin, StringComparison.OrdinalIgnoreCase)
        && (location.Length == origin.Length || location[origin.Length] is '/' or '?' or '#');

    private static HashSet<string> NamedByConnection(HeaderList headers) =>
        headers.Where(h => Is(h.Key, "Connection"))
            .SelectMany(h => h.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool Is(string name, string other) => name.Equals(other, StringComparison.OrdinalIgnoreCase);
}
