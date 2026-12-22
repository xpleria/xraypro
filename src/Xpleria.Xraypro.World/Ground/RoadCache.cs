namespace Xpleria.Xraypro.World.Ground;

// What a part of the cache is: a network (Item -1), the allowed points of a home node (Item -2 and below), or the
// route of a vehicle (Item 0 and above) in a trip.
internal readonly record struct CacheKey(int Band, int Column, int Item, long Trip)
{
    public static CacheKey Network((int Band, int Column) cell) => new(cell.Band, cell.Column, -1, 0);
}

// What was used last, up to a number of bytes in all. The bytes are estimated from the lengths of the arrays.
// The newest entry stays even if it is larger than the limit. Safe for use at the same time.
internal sealed class RoadCache(long maximumBytes)
{
    private readonly Lock _lock = new();
    private readonly LinkedList<(CacheKey Key, object Value, long Bytes)> _order = new();
    private readonly Dictionary<CacheKey, LinkedListNode<(CacheKey Key, object Value, long Bytes)>> _entries = [];
    private long _bytes;

    public long Bytes
    {
        get
        {
            lock (_lock)
            {
                return _bytes;
            }
        }
    }

    public object? Get(CacheKey key)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out LinkedListNode<(CacheKey Key, object Value, long Bytes)>? node))
            {
                return null;
            }

            _order.Remove(node);
            _order.AddFirst(node);
            return node.Value.Value;
        }
    }

    public void Add(CacheKey key, object value, long bytes)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out LinkedListNode<(CacheKey Key, object Value, long Bytes)>? old))
            {
                _order.Remove(old);
                _bytes -= old.Value.Bytes;
            }

            _entries[key] = _order.AddFirst((key, value, bytes));
            _bytes += bytes;
            while (_bytes > maximumBytes && _order.Count > 1)
            {
                (CacheKey last, _, long freed) = _order.Last!.Value;
                _order.RemoveLast();
                _entries.Remove(last);
                _bytes -= freed;
            }
        }
    }
}
