using System.Net.WebSockets;

namespace Gadbad.Proxy;

/// <summary>Carries messages between two open WebSockets until either side closes.</summary>
public static class WebSocketTunnel
{
    private const int BufferBytes = 16 * 1024;

    /// <summary>Returns the number of bytes that the API sent.</summary>
    /// <exception cref="ApiBrokeOffException">The API went away without closing.</exception>
    public static async Task<long> RunAsync(WebSocket client, WebSocket api, CancellationToken cancellation)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var fromApi = PumpAsync(api, client, stop.Token);
        var fromClient = PumpAsync(client, api, stop.Token);

        var first = await Task.WhenAny(fromApi, fromClient);
        if (!first.IsCompletedSuccessfully)
        {
            // One side is gone, so nothing will close the other in an orderly way.
            await stop.CancelAsync();
        }

        try
        {
            await fromClient;
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException)
        {
            // Browsers often leave without closing, for example on a page reload. That is not a failure.
        }

        try
        {
            return await fromApi;
        }
        catch (WebSocketException error) when (first == fromApi)
        {
            throw new ApiBrokeOffException(error);
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException)
        {
            return 0;
        }
    }

    private static async Task<long> PumpAsync(WebSocket from, WebSocket to, CancellationToken cancellation)
    {
        var buffer = new byte[BufferBytes];
        long total = 0;
        while (true)
        {
            var received = await from.ReceiveAsync(buffer.AsMemory(), cancellation);
            if (received.MessageType == WebSocketMessageType.Close)
            {
                if (to.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await to.CloseOutputAsync(CloseStatus(from), from.CloseStatusDescription, cancellation);
                }

                return total;
            }

            await to.SendAsync(buffer.AsMemory(0, received.Count), received.MessageType, received.EndOfMessage, cancellation);
            total += received.Count;
        }
    }

    /// <summary>"Empty" means that no status was sent. It can't be sent itself, so say that all went well.</summary>
    private static WebSocketCloseStatus CloseStatus(WebSocket socket) =>
        socket.CloseStatus is null or WebSocketCloseStatus.Empty ? WebSocketCloseStatus.NormalClosure : socket.CloseStatus.Value;
}
