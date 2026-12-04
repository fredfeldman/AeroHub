namespace AeroHub.Api.Services;

/// <summary>
/// Collects keyed updates between flushes and keeps only the latest value per key, so a
/// burst of updates for the same item (an aircraft reported on every dump1090 poll, say)
/// goes out once per flush instead of once per update. Thread-safe.
/// </summary>
public sealed class CoalescingBuffer<TItem>
{
    private readonly object _gate = new();
    private Dictionary<string, TItem> _pending = new(StringComparer.Ordinal);

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _pending.Count;
            }
        }
    }

    public void Add(string key, TItem item)
    {
        lock (_gate)
        {
            _pending[key] = item;
        }
    }

    /// <summary>Returns everything added since the last drain (latest per key) and empties the buffer.</summary>
    public IReadOnlyList<TItem> Drain()
    {
        Dictionary<string, TItem> drained;

        lock (_gate)
        {
            if (_pending.Count == 0)
            {
                return [];
            }

            drained = _pending;
            _pending = new Dictionary<string, TItem>(StringComparer.Ordinal);
        }

        return [.. drained.Values];
    }
}
