namespace RHI.Desktop.Views;

/// <summary>
/// #327 (upstream 2.9.6.3 "RHI keeps up to 120 covers in memory instead of every cover it has shown"): a map that keeps the
/// <see cref="Capacity"/> entries used last and forgets older ones. A forgotten value is not disposed (a tile may still show
/// it); it is freed once nothing uses it. UI thread only.
/// </summary>
internal sealed class RecentCache<TKey, TValue> where TKey : notnull
{
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _entries;
    private readonly LinkedList<(TKey Key, TValue Value)> _recent = new();

    public RecentCache(int capacity, IEqualityComparer<TKey>? comparer = null)
    {
        Capacity = Math.Max(1, capacity);
        _entries = new Dictionary<TKey, LinkedListNode<(TKey, TValue)>>(comparer);
    }

    public int Capacity { get; }

    public int Count => _entries.Count;

    public bool TryGetValue(TKey key, out TValue value)
    {
        if (_entries.TryGetValue(key, out var node))
        {
            _recent.Remove(node);
            _recent.AddFirst(node);
            value = node.Value.Value;
            return true;
        }
        value = default!;
        return false;
    }

    public void Set(TKey key, TValue value)
    {
        if (_entries.TryGetValue(key, out var old)) _recent.Remove(old);
        _entries[key] = _recent.AddFirst((key, value));
        while (_entries.Count > Capacity && _recent.Last is { } oldest)
        {
            _recent.RemoveLast();
            _entries.Remove(oldest.Value.Key);
        }
    }

    public void Clear()
    {
        _entries.Clear();
        _recent.Clear();
    }
}
