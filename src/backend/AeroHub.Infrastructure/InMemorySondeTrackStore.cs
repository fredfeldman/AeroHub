using AeroHub.Contracts;
using AeroHub.Core;

namespace AeroHub.Infrastructure;

public sealed class InMemorySondeTrackStore(IClock clock, IRecordStore? recordStore = null, ISettingsStore? settingsStore = null) : ISondeTrackStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, SondeTelemetrySnapshot> _tracks = new(StringComparer.OrdinalIgnoreCase);
    private bool _hydrated;
    private int _upsertsSincePrune;

    public event EventHandler<SondeTelemetrySnapshot>? TrackUpdated;

    private TimeSpan StaleAfter => TrackStaleness.Resolve(settingsStore);

    public IReadOnlyList<SondeTelemetrySnapshot> GetCurrentTracks()
    {
        lock (_gate)
        {
            EnsureHydrated();
            PruneStale();

            return _tracks.Values
                .Select(ApplyStaleState)
                .OrderBy(track => track.Serial)
                .ToArray();
        }
    }

    public bool Upsert(SondeTelemetrySnapshot track)
    {
        SondeTelemetrySnapshot normalized;

        lock (_gate)
        {
            // Load persisted tracks first so the out-of-order check sees them too.
            EnsureHydrated();

            if (++_upsertsSincePrune >= TrackStaleness.PruneEveryUpserts)
            {
                PruneStale();
            }

            if (_tracks.TryGetValue(track.Serial, out var existing) && existing.UpdatedAtUtc >= track.UpdatedAtUtc)
            {
                return false;
            }

            normalized = ApplyStaleState(track);
            _tracks[track.Serial] = normalized;
            recordStore?.SaveSondeTrack(normalized);

            if (normalized.Latitude is { } latitude && normalized.Longitude is { } longitude)
            {
                recordStore?.SaveSondePosition(new SondePositionSample(
                    normalized.Serial,
                    normalized.UpdatedAtUtc,
                    latitude,
                    longitude,
                    normalized.AltitudeMeters,
                    normalized.AscentRateMetersPerSecond));
            }
        }

        TrackUpdated?.Invoke(this, normalized);
        return true;
    }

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

        foreach (var persisted in recordStore.GetCurrentSondeTracks(clock.UtcNow, StaleAfter))
        {
            if (!_tracks.TryGetValue(persisted.Serial, out var existing) || existing.UpdatedAtUtc < persisted.UpdatedAtUtc)
            {
                _tracks[persisted.Serial] = persisted;
            }
        }
    }

    private void PruneStale()
    {
        _upsertsSincePrune = 0;
        var cutoff = clock.UtcNow - StaleAfter;

        foreach (var serial in _tracks.Where(pair => pair.Value.UpdatedAtUtc < cutoff).Select(pair => pair.Key).ToArray())
        {
            _tracks.Remove(serial);
        }
    }

    private SondeTelemetrySnapshot ApplyStaleState(SondeTelemetrySnapshot track)
    {
        return track with
        {
            IsStale = clock.UtcNow - track.UpdatedAtUtc > StaleAfter
        };
    }
}
