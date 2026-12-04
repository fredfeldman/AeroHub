using AeroHub.Contracts;
using AeroHub.Core;

namespace AeroHub.Infrastructure;

public sealed class InMemoryMessageBus(IRecordStore? recordStore = null) : IMessageBus
{
    private const int MaximumStoredMessages = 500;
    private readonly object _gate = new();
    private readonly List<NormalizedAviationMessage> _messages = [];
    private bool _hydrated;

    public event EventHandler<NormalizedAviationMessage>? MessageReceived;

    public ValueTask PublishAsync(NormalizedAviationMessage message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            EnsureHydrated();

            // Saved first: if that fails, the message isn't left in the recent list without
            // having been broadcast or stored.
            recordStore?.SaveMessage(message);
            _messages.Add(message);

            if (_messages.Count > MaximumStoredMessages)
            {
                _messages.RemoveRange(0, _messages.Count - MaximumStoredMessages);
            }
        }

        MessageReceived?.Invoke(this, message);
        return ValueTask.CompletedTask;
    }

    public IReadOnlyList<NormalizedAviationMessage> GetRecent(int limit)
    {
        var boundedLimit = Math.Clamp(limit, 1, MaximumStoredMessages);

        lock (_gate)
        {
            EnsureHydrated();

            return _messages
                .OrderByDescending(message => message.Sequence)
                .Take(boundedLimit)
                .ToArray();
        }
    }

    /// <summary>
    /// Seeds the recent-message window from the record store once, so persisted history
    /// stays visible after a restart instead of disappearing on the first new message.
    /// </summary>
    private void EnsureHydrated()
    {
        if (_hydrated)
        {
            return;
        }

        _hydrated = true;

        if (recordStore is null)
        {
            return;
        }

        _messages.InsertRange(0, recordStore.GetRecentMessages(MaximumStoredMessages).OrderBy(message => message.Sequence));
    }
}
