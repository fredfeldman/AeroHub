using AeroHub.Contracts;
using AeroHub.Core;

namespace AeroHub.Infrastructure;

/// <summary>
/// The newest 1,000 Remote ID observations, in memory and (with a record store) saved in the
/// background. The record store keeps the same newest 1,000, so this list decides what is new.
/// </summary>
public sealed class InMemoryRemoteIdObservationStore : IRemoteIdObservationStore, IDisposable
{
    private const int MaximumObservations = 1000;
    private readonly object _gate = new();
    private readonly List<RemoteIdObservation> _observations = [];
    private readonly HashSet<string> _observationIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly RemoteIdObservationWriter? _writer;

    public InMemoryRemoteIdObservationStore(IRecordStore? recordStore = null)
    {
        if (recordStore is null)
        {
            return;
        }

        _writer = new RemoteIdObservationWriter(recordStore);

        foreach (var observation in recordStore.GetRecentRemoteIdObservations(MaximumObservations).Reverse())
        {
            _observations.Add(observation);
            _observationIds.Add(observation.Id);
        }

        _observations.Sort(CompareByReceivedAt);
    }

    public event EventHandler<RemoteIdObservation>? ObservationReceived;

    public event EventHandler? SnapshotChanged;

    public IReadOnlyList<RemoteIdObservation> GetRecent(int limit)
    {
        var boundedLimit = Math.Clamp(limit, 1, MaximumObservations);

        lock (_gate)
        {
            return _observations
                .OrderByDescending(observation => observation.ReceivedAtUtc)
                .ThenByDescending(observation => observation.Id, StringComparer.Ordinal)
                .Take(boundedLimit)
                .ToArray();
        }
    }

    public bool Add(RemoteIdObservation observation)
    {
        lock (_gate)
        {
            if (_observationIds.Contains(observation.Id))
            {
                return false;
            }

            // Older than everything kept when the list is full: it would be trimmed at once,
            // here and in the record store, so it isn't accepted.
            if (_observations.Count >= MaximumObservations && CompareByReceivedAt(observation, _observations[0]) < 0)
            {
                return false;
            }

            _observationIds.Add(observation.Id);
            _writer?.Enqueue(observation);

            _observations.Add(observation);
            _observations.Sort(CompareByReceivedAt);

            if (_observations.Count > MaximumObservations)
            {
                foreach (var expired in _observations.Take(_observations.Count - MaximumObservations))
                {
                    _observationIds.Remove(expired.Id);
                }

                _observations.RemoveRange(0, _observations.Count - MaximumObservations);
            }
        }

        ObservationReceived?.Invoke(this, observation);
        return true;
    }

    public void PruneOlderThan(DateTimeOffset receivedBeforeUtc)
    {
        var changed = false;
        lock (_gate)
        {
            var expired = _observations.Where(item => item.ReceivedAtUtc < receivedBeforeUtc).ToArray();
            changed = expired.Length > 0;
            foreach (var observation in expired)
            {
                _observationIds.Remove(observation.Id);
            }

            _observations.RemoveAll(item => item.ReceivedAtUtc < receivedBeforeUtc);
        }

        if (changed)
        {
            SnapshotChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public Task FlushAsync() => _writer?.FlushAsync() ?? Task.CompletedTask;

    /// <summary>Saves whatever is still queued before the app exits.</summary>
    public void Dispose() => _writer?.Dispose();

    private static int CompareByReceivedAt(RemoteIdObservation left, RemoteIdObservation right)
    {
        var timestampOrder = left.ReceivedAtUtc.CompareTo(right.ReceivedAtUtc);
        return timestampOrder != 0 ? timestampOrder : StringComparer.Ordinal.Compare(left.Id, right.Id);
    }
}