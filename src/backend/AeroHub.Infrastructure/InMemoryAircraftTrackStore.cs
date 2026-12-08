using AeroHub.Contracts;
using AeroHub.Core;

namespace AeroHub.Infrastructure;

public sealed class InMemoryAircraftTrackStore(IClock clock, IRecordStore? recordStore = null, ISettingsStore? settingsStore = null) : IAircraftTrackStore, IDisposable
{
    private readonly object _gate = new();

    // Saves happen off the lock: with a slow disk, 2-3 commits per update held up every
    // receiver behind this lock.
    private readonly TrackPersistenceWriter? _writer = recordStore is null ? null : new TrackPersistenceWriter(recordStore);
    private readonly Dictionary<string, AircraftTrackSnapshot> _tracks = new(StringComparer.OrdinalIgnoreCase);

    // When each track's squawk/emergency was last heard: a position can be older than the
    // squawk that came with it, so the track's own time doesn't say how fresh its status is.
    private readonly Dictionary<string, DateTimeOffset> _statusHeardAt = new(StringComparer.OrdinalIgnoreCase);
    private bool _hydrated;
    private int _upsertsSincePrune;

    public event EventHandler<AircraftTrackSnapshot>? TrackUpdated;

    private TimeSpan StaleAfter => TrackStaleness.Resolve(settingsStore);

    public IReadOnlyList<AircraftTrackSnapshot> GetCurrentTracks()
    {
        lock (_gate)
        {
            EnsureHydrated();
            PruneStale();

            return _tracks.Values
                .Select(ApplyStaleState)
                .OrderBy(track => track.AircraftIdentifier)
                .ToArray();
        }
    }

    public bool Upsert(AircraftTrackSnapshot track)
    {
        AircraftTrackSnapshot normalized;

        lock (_gate)
        {
            // Load persisted tracks first so the out-of-order check sees them too.
            EnsureHydrated();

            if (++_upsertsSincePrune >= TrackStaleness.PruneEveryUpserts)
            {
                PruneStale();
            }

            if (_tracks.TryGetValue(track.AircraftIdentifier, out var existing))
            {
                if (existing.UpdatedAtUtc >= track.UpdatedAtUtc)
                {
                    return false;
                }

                track = MergeRemoteIdMetadata(existing, track);

                // Sources such as ACARS don't report the squawk; keep the last one a receiver
                // reported rather than wiping an emergency off the map and the SBS feed. Not from
                // a stale track, though: an aircraft back after hours isn't still squawking 7700.
                if (track.Squawk is null && track.Emergency is null && track.UpdatedAtUtc - existing.UpdatedAtUtc <= StaleAfter)
                {
                    track = track with { Squawk = existing.Squawk, Emergency = existing.Emergency };
                }
                else if (_statusHeardAt.TryGetValue(track.AircraftIdentifier, out var statusHeardAt) && statusHeardAt > track.UpdatedAtUtc)
                {
                    // A newer status report already arrived on its own; this position's is older.
                    track = track with { Squawk = existing.Squawk, Emergency = existing.Emergency };
                }
                else if (track.Squawk is not null || track.Emergency is not null)
                {
                    _statusHeardAt[track.AircraftIdentifier] = track.UpdatedAtUtc;
                }
            }
            else if (track.Squawk is not null || track.Emergency is not null)
            {
                _statusHeardAt[track.AircraftIdentifier] = track.UpdatedAtUtc;
            }

            normalized = ApplyStaleState(track) with { StatusHeardAtUtc = StatusHeardAfter(track.AircraftIdentifier, track.UpdatedAtUtc) };
            _tracks[track.AircraftIdentifier] = normalized;

            // Queued under the lock so each aircraft's writes keep their order.
            _writer?.Enqueue(normalized, normalized.Latitude is { } latitude && normalized.Longitude is { } longitude
                ? new AircraftPositionSample(
                    normalized.AircraftIdentifier,
                    normalized.UpdatedAtUtc,
                    latitude,
                    longitude,
                    normalized.AltitudeFeet,
                    normalized.GroundSpeedKnots,
                    normalized.TrackDegrees)
                : null);
        }

        TrackUpdated?.Invoke(this, normalized);
        return true;
    }

    public bool UpdateStatus(string aircraftIdentifier, string? squawk, string? emergency, DateTimeOffset? heardAtUtc = null)
    {
        if (squawk is null && emergency is null)
        {
            return false;
        }

        AircraftTrackSnapshot updated;

        lock (_gate)
        {
            EnsureHydrated();

            if (!_tracks.TryGetValue(aircraftIdentifier, out var existing)
                || clock.UtcNow - existing.UpdatedAtUtc > StaleAfter
                || (existing.Squawk == squawk && existing.Emergency == emergency))
            {
                return false;
            }

            var lastHeard = _statusHeardAt.TryGetValue(aircraftIdentifier, out var heard) ? heard : existing.UpdatedAtUtc;

            if (heardAtUtc is { } reportHeard)
            {
                if (reportHeard < lastHeard)
                {
                    return false;
                }

                _statusHeardAt[aircraftIdentifier] = reportHeard;
            }

            // The position and its time stay as they were; only the status is newer.
            updated = existing with { Squawk = squawk, Emergency = emergency, StatusHeardAtUtc = StatusHeardAfter(aircraftIdentifier, existing.UpdatedAtUtc) };
            _tracks[aircraftIdentifier] = updated;

            // Saved too, so a restart doesn't bring back the old squawk (and an ended emergency).
            _writer?.Enqueue(updated, null);
        }

        TrackUpdated?.Invoke(this, updated);
        return true;
    }

    public Task FlushAsync() => _writer?.FlushAsync() ?? Task.CompletedTask;

    /// <summary>Saves whatever is still queued before the app exits.</summary>
    public void Dispose() => _writer?.Dispose();

    public void PruneOlderThan(DateTimeOffset updatedBeforeUtc)
    {
        var pruned = 0;

        lock (_gate)
        {
            EnsureHydrated();

            foreach (var identifier in _tracks.Values
                .Where(track => track.UpdatedAtUtc < updatedBeforeUtc)
                .Select(track => track.AircraftIdentifier)
                .ToArray())
            {
                _tracks.Remove(identifier);
                _statusHeardAt.Remove(identifier);
                pruned++;
            }
        }

        // Only when something went: listeners resend every track.
        if (pruned > 0)
        {
            TracksPruned?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? TracksPruned;

    private static AircraftTrackSnapshot MergeRemoteIdMetadata(AircraftTrackSnapshot existing, AircraftTrackSnapshot incoming)
    {
        if (!string.Equals(existing.SourceType, "Remote ID drone", StringComparison.Ordinal)
            || !string.Equals(incoming.SourceType, "Remote ID drone", StringComparison.Ordinal))
        {
            return incoming;
        }

        return incoming with
        {
            RemoteIdSerialNumber = incoming.RemoteIdSerialNumber ?? existing.RemoteIdSerialNumber,
            RemoteIdOperatorId = incoming.RemoteIdOperatorId ?? existing.RemoteIdOperatorId,
            RemoteIdOperationType = incoming.RemoteIdOperationType ?? existing.RemoteIdOperationType,
            RemoteIdUasIdType = incoming.RemoteIdUasIdType ?? existing.RemoteIdUasIdType,
            RemoteIdUaType = incoming.RemoteIdUaType ?? existing.RemoteIdUaType,
            RemoteIdOperatorIdType = incoming.RemoteIdOperatorIdType ?? existing.RemoteIdOperatorIdType,
            RemoteIdOperationTypeSource = incoming.RemoteIdOperationTypeSource ?? existing.RemoteIdOperationTypeSource
        };
    }

    /// <summary>
    /// After a restart, seed memory with the still-fresh tracks from the record store once.
    /// Previously the store was only consulted while memory was empty, so the first live
    /// update made every restored track vanish.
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

        foreach (var persisted in recordStore.GetCurrentTracks(clock.UtcNow, StaleAfter))
        {
            if (!_tracks.TryGetValue(persisted.AircraftIdentifier, out var existing) || existing.UpdatedAtUtc < persisted.UpdatedAtUtc)
            {
                _tracks[persisted.AircraftIdentifier] = persisted;

                if (persisted.StatusHeardAtUtc is { } statusHeardAt)
                {
                    _statusHeardAt[persisted.AircraftIdentifier] = statusHeardAt;
                }
            }
        }
    }

    /// <summary>Drops expired tracks so memory doesn't grow with every aircraft ever seen.</summary>
    private void PruneStale()
    {
        _upsertsSincePrune = 0;
        var cutoff = clock.UtcNow - StaleAfter;

        foreach (var identifier in _tracks.Where(pair => pair.Value.UpdatedAtUtc < cutoff).Select(pair => pair.Key).ToArray())
        {
            _tracks.Remove(identifier);
            _statusHeardAt.Remove(identifier);
        }
    }

    /// <summary>The status's own time, when it is newer than the track's position.</summary>
    private DateTimeOffset? StatusHeardAfter(string aircraftIdentifier, DateTimeOffset updatedAtUtc)
    {
        return _statusHeardAt.TryGetValue(aircraftIdentifier, out var heardAt) && heardAt > updatedAtUtc ? heardAt : null;
    }

    private AircraftTrackSnapshot ApplyStaleState(AircraftTrackSnapshot track)
    {
        return track with
        {
            IsStale = clock.UtcNow - track.UpdatedAtUtc > StaleAfter
        };
    }
}