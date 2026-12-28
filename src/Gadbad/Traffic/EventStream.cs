using System.Collections.Concurrent;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Gadbad.Traffic;

/// <summary>Passes events to every open dashboard. A dashboard that falls behind loses its oldest events.</summary>
public sealed class EventStream
{
    private const int Backlog = 2000;

    private readonly ConcurrentDictionary<Guid, Channel<SseItem<object>>> _listeners = new();

    public void Publish(string type, object data)
    {
        var item = new SseItem<object>(data, type);
        foreach (var listener in _listeners.Values)
        {
            listener.Writer.TryWrite(item);
        }
    }

    public async IAsyncEnumerable<SseItem<object>> Listen([EnumeratorCancellation] CancellationToken cancellation)
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<SseItem<object>>(
            new BoundedChannelOptions(Backlog) { FullMode = BoundedChannelFullMode.DropOldest });
        _listeners[id] = channel;

        try
        {
            // Lets the dashboard know that it is listening, so it can load what came before without a gap.
            yield return new SseItem<object>(new { }, "ready");

            await foreach (var item in channel.Reader.ReadAllAsync(cancellation))
            {
                yield return item;
            }
        }
        finally
        {
            _listeners.TryRemove(id, out _);
        }
    }
}
