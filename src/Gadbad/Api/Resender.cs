using System.Text;
using Gadbad.Proxy;
using Gadbad.Traffic;

namespace Gadbad.Api;

/// <summary>Sends a captured request through the proxy once more.</summary>
public sealed class Resender(Addresses addresses, ApiClient api)
{
    public async Task SendAsync(Exchange exchange, ExchangeDetail detail, CancellationToken cancellation)
    {
        var body = new RequestBody(Encoding.UTF8.GetBytes(detail.RequestBody.Text ?? ""), exchange.BodyHash);
        try
        {
            using var answer = await api.SendAsync(
                new Uri(addresses.Proxy), exchange.Method, exchange.Path + exchange.Query, detail.RequestHeaders, body, cancellation);
            await answer.Body.CopyToAsync(Stream.Null, cancellation);
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            // A fault may have struck this one too. It is in the traffic log either way.
        }
    }
}
