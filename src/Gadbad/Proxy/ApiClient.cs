using System.Net;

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
        var address = target.GetLeftPart(UriPartial.Authority) + target.AbsolutePath.TrimEnd('/') + rawPathAndQuery;
        using var message = new HttpRequestMessage(new HttpMethod(method), address);

        if (body.Bytes.Length > 0 || HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method))
        {
            message.Content = new ByteArrayContent(body.Bytes);
        }

        HeaderRules.CopyTo(message, headers);
        var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellation);
        return await Answer.FromAsync(response, cancellation);
    }

    public void Dispose() => _http.Dispose();
}
