using AeroHub.Contracts;
using AeroHub.Core;

namespace AeroHub.Infrastructure.Alerts;

/// <summary>
/// Raises an alert when an aircraft starts squawking 7500/7600/7700 or reports an ADS-B
/// emergency status, and clears it when the aircraft reports a normal status or hasn't been
/// heard for the stale-track timeout. Each aircraft has at most one active alert; a change of
/// emergency (7600 to 7700, say) clears the old alert and raises the new one.
/// </summary>
public sealed class AircraftAlertMonitor : IAircraftAlertMonitor, IDisposable
{
    public const string ClearedReportedNormal = "reported-normal";
    public const string ClearedNotHeard = "not-heard";
    public const string ClearedSuperseded = "superseded";
    private const int ClearedHistory = 20;
    private static readonly TimeSpan SilenceCheckInterval = TimeSpan.FromSeconds(30);

    private readonly IClock _clock;
    private readonly IAircraftTrackStore _trackStore;
    private readonly ISettingsStore? _settingsStore;
    private readonly object _gate = new();
    private readonly Dictionary<string, AircraftAlert> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<AircraftAlert> _cleared = new();
    private readonly CancellationTokenSource _disposed = new();
    private int _sequence;

    public AircraftAlertMonitor(IClock clock, IAircraftTrackStore trackStore, ISettingsStore? settingsStore = null)
    {
        _clock = clock;
        _trackStore = trackStore;
        _settingsStore = settingsStore;
        _trackStore.TrackUpdated += OnTrackUpdated;
        _ = WatchForSilenceAsync(_disposed.Token);
    }

    public event EventHandler<AircraftAlert>? AlertRaised;

    public event EventHandler<AircraftAlert>? AlertCleared;

    public IReadOnlyList<AircraftAlert> GetAlerts()
    {
        lock (_gate)
        {
            return [.. _active.Values.OrderByDescending(alert => alert.RaisedAtUtc), .. _cleared];
        }
    }

    /// <summary>Clears alerts for aircraft not heard within the stale-track timeout. Runs every 30 s.</summary>
    public void ClearSilentAircraft()
    {
        var cutoff = _clock.UtcNow - TrackStaleness.Resolve(_settingsStore);
        List<AircraftAlert> cleared = [];

        lock (_gate)
        {
            foreach (var alert in _active.Values.Where(alert => alert.LastSeenAtUtc < cutoff).ToArray())
            {
                cleared.Add(ClearLocked(alert, ClearedNotHeard));
            }
        }

        foreach (var alert in cleared)
        {
            AlertCleared?.Invoke(this, alert);
        }
    }

    public void Dispose()
    {
        _disposed.Cancel();
        _trackStore.TrackUpdated -= OnTrackUpdated;
    }

    private void OnTrackUpdated(object? sender, AircraftTrackSnapshot track)
    {
        var condition = AircraftAlertRules.Classify(track.Squawk, track.Emergency);
        AircraftAlert? cleared = null;
        AircraftAlert? raised = null;

        lock (_gate)
        {
            _active.TryGetValue(track.AircraftIdentifier, out var current);

            if (condition is null)
            {
                // Only a source that reports squawk/emergency can say the emergency is over.
                if (current is not null && AircraftAlertRules.ReportsStatus(track.Squawk, track.Emergency))
                {
                    cleared = ClearLocked(current, ClearedReportedNormal);
                }
            }
            else if (current is not null && current.Kind == condition.Kind)
            {
                _active[track.AircraftIdentifier] = current with
                {
                    Squawk = track.Squawk ?? current.Squawk,
                    Emergency = track.Emergency ?? current.Emergency,
                    Callsign = track.Callsign ?? current.Callsign,
                    Registration = track.Registration ?? current.Registration,
                    Latitude = track.Latitude ?? current.Latitude,
                    Longitude = track.Longitude ?? current.Longitude,
                    AltitudeFeet = track.AltitudeFeet ?? current.AltitudeFeet,
                    LastSeenAtUtc = Max(current.LastSeenAtUtc, track.UpdatedAtUtc),
                };
            }
            else
            {
                if (current is not null)
                {
                    cleared = ClearLocked(current, ClearedSuperseded);
                }

                raised = new AircraftAlert(
                    $"alert-{++_sequence}",
                    track.AircraftIdentifier,
                    condition.Kind,
                    condition.Severity,
                    condition.Description,
                    track.Squawk,
                    track.Emergency,
                    track.Callsign,
                    track.Registration,
                    track.Latitude,
                    track.Longitude,
                    track.AltitudeFeet,
                    _clock.UtcNow,
                    track.UpdatedAtUtc);
                _active[track.AircraftIdentifier] = raised;
            }
        }

        if (cleared is not null)
        {
            AlertCleared?.Invoke(this, cleared);
        }

        if (raised is not null)
        {
            AlertRaised?.Invoke(this, raised);
        }
    }

    private AircraftAlert ClearLocked(AircraftAlert alert, string reason)
    {
        var cleared = alert with { ClearedAtUtc = _clock.UtcNow, ClearedReason = reason };
        _active.Remove(alert.AircraftIdentifier);
        _cleared.AddFirst(cleared);

        while (_cleared.Count > ClearedHistory)
        {
            _cleared.RemoveLast();
        }

        return cleared;
    }

    private async Task WatchForSilenceAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(SilenceCheckInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                ClearSilentAircraft();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
