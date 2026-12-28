using System.Net;
using System.Net.WebSockets;
using System.Text;

namespace Gadbad.Proxy;

/// <summary>Sends requests on to the real API.</summary>
public sealed class ApiClient : IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        // A proxy passes these on. The client decides what to do with them.
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None,
        // Latin-1 keeps every byte of a header as it was.
        RequestHeaderEncodingSelector = (_, _) => Encoding.Latin1,
        ResponseHeaderEncodingSelector = (_, _) => Encoding.Latin1,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        SslOptions =
        {
            // Development certificates are often untrusted. Accept them from this computer only.
            RemoteCertificateValidationCallback = (sender, _, _, errors) =>
                errors == System.Net.Security.SslPolicyErrors.None
                || (sender is System.Net.Security.SslStream { TargetHostName: var host } && IsThisComputer(host)),
        },
    })
    {
        // How long to wait is the client's decision too.
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public static bool IsThisComputer(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));

    public async Task<Answer> SendAsync(
        Uri target,
        string method,
        string rawPathAndQuery,
        IReadOnlyList<KeyValuePair<string, string>> headers,
        RequestBody body,
        CancellationToken cancellation)
    {
        using var message = new HttpRequestMessage(new HttpMethod(method), AddressOf(target, rawPathAndQuery));

        if (body.Bytes.Length > 0 || HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method))
        {
            message.Content = new ByteArrayContent(body.Bytes);
        }

        HeaderRules.CopyTo(message, headers);
        var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellation);
        return await Answer.FromAsync(response, cancellation);
    }

    /// <summary>Opens a WebSocket to the real API with the client's headers.</summary>
    public async Task<ClientWebSocket> OpenWebSocketAsync(
        Uri target,
        string rawPathAndQuery,
        IReadOnlyList<KeyValuePair<string, string>> headers,
        IEnumerable<string> protocols,
        CancellationToken cancellation)
    {
        var address = new UriBuilder(AddressOf(target, rawPathAndQuery)) { Scheme = target.Scheme == Uri.UriSchemeHttps ? "wss" : "ws" };
        var socket = new ClientWebSocket();
        try
        {
            foreach (var group in HeaderRules.ForWebSocket(headers).GroupBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
            {
                socket.Options.SetRequestHeader(group.Key, string.Join(", ", group.Select(h => h.Value)));
            }

            foreach (var protocol in protocols)
            {
                socket.Options.AddSubProtocol(protocol);
            }

            await socket.ConnectAsync(address.Uri, _http, cancellation);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static string AddressOf(Uri target, string rawPathAndQuery) =>
        target.GetLeftPart(UriPartial.Authority) + target.AbsolutePath.TrimEnd('/') + rawPathAndQuery;

    public void Dispose() => _http.Dispose();
}
