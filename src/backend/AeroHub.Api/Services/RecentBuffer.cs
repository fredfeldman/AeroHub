namespace AeroHub.Api.Services;

/// <summary>
/// Collects items between flushes and keeps only the newest <c>capacity</c>, in arrival
/// order. For streams where the console only shows the latest few (messages, import
/// diagnostics): a 64 MB import produces hundreds of thousands of them, and sending each one
/// would flood every connection. The full set stays in storage and the HTTP endpoints.
/// Thread-safe.
/// </summary>
public sealed class RecentBuffer<TItem>(int capacity)
{
    private readonly object _gate = new();
    private Queue<TItem> _pending = new();
    private long _dropped;

    public void Add(TItem item)
    {
        lock (_gate)
        {
            _pending.Enqueue(item);

            if (_pending.Count > capacity)
            {
                _pending.Dequeue();
                _dropped++;
            }
        }
    }

    /// <summary>The newest items since the last drain, oldest first, and how many older ones were skipped.</summary>
    public (IReadOnlyList<TItem> Items, long Skipped) Drain()
    {
        Queue<TItem> drained;
        long skipped;

        lock (_gate)
        {
            if (_pending.Count == 0)
            {
                return ([], 0);
            }

            drained = _pending;
            skipped = _dropped;
            _pending = new Queue<TItem>();
            _dropped = 0;
        }

        return ([.. drained], skipped);
    }
}
