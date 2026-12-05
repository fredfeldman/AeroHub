using AeroHub.Contracts;
using AeroHub.Core;

namespace AeroHub.Infrastructure;

public sealed class InMemoryRemoteIdObservationStore : IRemoteIdObservationStore
{
    private const int MaximumObservations = 1000;
    private readonly object _gate = new();
    private readonly List<RemoteIdObservation> _observations = [];
    private readonly HashSet<string> _observationIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly IRecordStore? _recordStore;

    public InMemoryRemoteIdObservationStore(IRecordStore? recordStore = null)
    {
        _recordStore = recordStore;
        if (recordStore is null)
        {
            return;
        }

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

            if (_recordStore is not null && !_recordStore.SaveRemoteIdObservation(observation))
            {
                return false;
            }

            _observationIds.Add(observation.Id);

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

    private static int CompareByReceivedAt(RemoteIdObservation left, RemoteIdObservation right)
    {
        var timestampOrder = left.ReceivedAtUtc.CompareTo(right.ReceivedAtUtc);
        return timestampOrder != 0 ? timestampOrder : StringComparer.Ordinal.Compare(left.Id, right.Id);
    }
}