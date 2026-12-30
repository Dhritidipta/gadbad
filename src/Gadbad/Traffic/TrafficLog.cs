namespace Gadbad.Traffic;

/// <summary>Keeps the most recent exchanges in memory. Nothing here is written to disk.</summary>
public sealed class TrafficLog(EventStream events, int capacity = TrafficLog.DefaultCapacity)
{
    public const int DefaultCapacity = 1000;

    private readonly Lock _lock = new();
    private readonly LinkedList<long> _order = [];
    private readonly Dictionary<long, (Exchange Exchange, ExchangeDetail Detail)> _byId = [];
    private long _lastId;

    public Exchange Start(Exchange exchange, ExchangeDetail detail)
    {
        lock (_lock)
        {
            exchange = exchange with { Id = ++_lastId };
            _byId[exchange.Id] = (exchange, detail);
            _order.AddLast(exchange.Id);

            if (_order.Count > capacity)
            {
                _byId.Remove(_order.First!.Value);
                _order.RemoveFirst();
            }
        }

        events.Publish("exchange", exchange);
        return exchange;
    }

    public void Update(Exchange exchange, ExchangeDetail? detail = null)
    {
        lock (_lock)
        {
            if (!_byId.TryGetValue(exchange.Id, out var current))
            {
                return;
            }

            _byId[exchange.Id] = (exchange, detail ?? current.Detail);
        }

        events.Publish("exchange", exchange);
    }

    public IReadOnlyList<Exchange> All()
    {
        lock (_lock)
        {
            return [.. _order.Select(id => _byId[id].Exchange)];
        }
    }

    public (Exchange Exchange, ExchangeDetail Detail)? Find(long id)
    {
        lock (_lock)
        {
            return _byId.TryGetValue(id, out var found) ? found : null;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _order.Clear();
            _byId.Clear();
        }

        events.Publish("cleared", new { });
    }
}
