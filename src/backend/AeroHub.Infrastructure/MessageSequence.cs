using AeroHub.Core;

namespace AeroHub.Infrastructure;

/// <summary>
/// Continues numbering after the highest sequence already in the record store, so a
/// restart never reissues an ID that the store would silently ignore as a duplicate.
/// </summary>
public sealed class MessageSequence : IMessageSequence
{
    private long _current;

    public MessageSequence(IRecordStore? recordStore = null)
    {
        _current = Math.Max(0, recordStore?.GetMaxMessageSequence() ?? 0);
    }

    public long Next() => Interlocked.Increment(ref _current);
}
