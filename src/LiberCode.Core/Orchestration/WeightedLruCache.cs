namespace LiberCode.Core.Orchestration;

/// <summary>Small in-memory cache bounded by both entry count and retained weight.</summary>
internal sealed class WeightedLruCache<TKey, TValue>(int maxEntries, int maxBytes)
    where TKey : notnull where TValue : class
{
    private sealed record Entry(TKey Key, TValue Value, int Bytes);
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _index = [];
    private readonly LinkedList<Entry> _recent = new();
    private readonly Lock _gate = new();
    private int _bytes;

    public TValue? Get(TKey key)
    {
        lock (_gate)
        {
            if (!_index.TryGetValue(key, out var node)) return null;
            _recent.Remove(node);
            _recent.AddFirst(node);
            return node.Value.Value;
        }
    }

    public void Set(TKey key, TValue value, int bytes)
    {
        if (maxEntries <= 0 || bytes < 0 || bytes > maxBytes) return;
        lock (_gate)
        {
            if (_index.TryGetValue(key, out var existing)) Remove(existing);
            while (_recent.Last is { } oldest && (_index.Count >= maxEntries || _bytes > maxBytes - bytes))
                Remove(oldest);
            _index.Add(key, _recent.AddFirst(new Entry(key, value, bytes)));
            _bytes += bytes;
        }
    }

    private void Remove(LinkedListNode<Entry> node)
    {
        _bytes -= node.Value.Bytes;
        _index.Remove(node.Value.Key);
        _recent.Remove(node);
    }
}
