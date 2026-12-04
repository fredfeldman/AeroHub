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
    private readonly IRecordStore? _recordStore;
    private readonly object _gate = new();

    // Held while working out a change and publishing it, so subscribers always see an alert's
    // raise before its clear, even when two sources report the same aircraft at once.
    private readonly object _publishGate = new();
    private readonly Dictionary<string, AircraftAlert> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<AircraftAlert> _cleared = new();
    private readonly CancellationTokenSource _disposed = new();

    // Ids must not repeat after a restart: clients and desktop notifications key on them.
    private readonly string _idPrefix;
    private int _sequence;

    public AircraftAlertMonitor(IClock clock, IAircraftTrackStore trackStore, ISettingsStore? settingsStore = null, IRecordStore? recordStore = null)
    {
        _clock = clock;
        _trackStore = trackStore;
        _settingsStore = settingsStore;
        _recordStore = recordStore;
        _idPrefix = clock.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

        // Alerts from before a restart keep their ids and raise times, so consoles don't take an
        // ongoing emergency for a new one and the banner still says when it began.
        RestoreSavedAlerts();

        // Tracks restored after a restart don't raise TrackUpdated; pick up any emergency they carry.
        foreach (var track in _trackStore.GetCurrentTracks().Where(track => !track.IsStale))
        {
            Observe(ToReport(track));
        }

        // A saved alert for an aircraft that has since gone quiet ends now, not 30 s from now.
        ClearSilentAircraft();
        SaveAlerts();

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
        lock (_publishGate)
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

            if (cleared.Count > 0)
            {
                SaveAlerts();
            }

            foreach (var alert in cleared)
            {
                AlertCleared?.Invoke(this, alert);
            }
        }
    }

    public void Observe(AircraftStatusReport report)
    {
        lock (_publishGate)
        {
            // Recorded data (an old capture being imported, say) is history, not a live emergency.
            if (report.HeardAtUtc < _clock.UtcNow - TrackStaleness.Resolve(_settingsStore))
            {
                return;
            }

            var condition = AircraftAlertRules.Classify(report.Squawk, report.Emergency);
            AircraftAlert? cleared = null;
            AircraftAlert? raised = null;

            lock (_gate)
            {
                _active.TryGetValue(report.AircraftIdentifier, out var current);

                // A report heard before the alert's latest one (a lagging second receiver, or two
                // receivers' events crossing) is out of date: it can't end or replace the alert.
                var isOutOfDate = current is not null && report.HeardAtUtc < current.LastSeenAtUtc;

                // A source that sends only the squawk can't tell "medical" from "emergency": its
                // 7700 confirms an alert raised from the status field, rather than replacing it
                // (which would clear and re-raise it on every poll with a mixed set of sources).
                var confirmsStatusAlert = current is not null && condition is not null && report.Emergency is null
                    && current.Emergency is not null && AircraftAlertRules.Classify(current.Squawk, null)?.Kind == condition.Kind;

                if (isOutOfDate)
                {
                    // Ignored; the newer report already set the alert's state.
                }
                else if (condition is null)
                {
                    // Only a source that reports squawk/emergency can say the emergency is over.
                    if (current is not null && AircraftAlertRules.ReportsStatus(report.Squawk, report.Emergency))
                    {
                        cleared = ClearLocked(current, ClearedReportedNormal);
                    }
                }
                else if (current is not null && (current.Kind == condition.Kind || confirmsStatusAlert))
                {
                    _active[report.AircraftIdentifier] = current with
                    {
                        Squawk = report.Squawk ?? current.Squawk,
                        Emergency = report.Emergency ?? current.Emergency,
                        Callsign = report.Callsign ?? current.Callsign,
                        Registration = report.Registration ?? current.Registration,
                        Latitude = report.Latitude ?? current.Latitude,
                        Longitude = report.Longitude ?? current.Longitude,
                        AltitudeFeet = report.AltitudeFeet ?? current.AltitudeFeet,
                        LastSeenAtUtc = Max(current.LastSeenAtUtc, report.HeardAtUtc),
                    };
                }
                else
                {
                    if (current is not null)
                    {
                        cleared = ClearLocked(current, ClearedSuperseded);
                    }

                    raised = new AircraftAlert(
                        $"alert-{_idPrefix}-{++_sequence}",
                        report.AircraftIdentifier,
                        condition.Kind,
                        condition.Severity,
                        condition.Description,
                        report.Squawk,
                        report.Emergency,
                        report.Callsign,
                        report.Registration,
                        report.Latitude,
                        report.Longitude,
                        report.AltitudeFeet,
                        _clock.UtcNow,
                        report.HeardAtUtc);
                    _active[report.AircraftIdentifier] = raised;
                }
            }

            if (cleared is not null || raised is not null)
            {
                SaveAlerts();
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
    }

    public void Dispose()
    {
        _disposed.Cancel();
        _trackStore.TrackUpdated -= OnTrackUpdated;
    }

    private void OnTrackUpdated(object? sender, AircraftTrackSnapshot track) => Observe(ToReport(track));

    private void RestoreSavedAlerts()
    {
        if (_recordStore is null)
        {
            return;
        }

        IReadOnlyList<AircraftAlert> saved;

        try
        {
            saved = _recordStore.GetSavedAlerts();
        }
        catch (Exception)
        {
            // Unreadable saved alerts: start fresh; the tracks still raise any ongoing emergency.
            return;
        }

        lock (_gate)
        {
            foreach (var alert in saved)
            {
                if (alert.IsActive)
                {
                    _active.TryAdd(alert.AircraftIdentifier, alert);
                }
                else if (_cleared.Count < ClearedHistory)
                {
                    _cleared.AddLast(alert);
                }
            }
        }
    }

    /// <summary>Called with the publish gate held, so saves happen in the order changes do.</summary>
    private void SaveAlerts()
    {
        if (_recordStore is null)
        {
            return;
        }

        try
        {
            _recordStore.SaveAlerts(GetAlerts());
        }
        catch (Exception)
        {
            // Saving is best effort: a full disk must not stop alerts reaching the consoles.
        }
    }

    private static AircraftStatusReport ToReport(AircraftTrackSnapshot track) => new(
        track.AircraftIdentifier,
        track.UpdatedAtUtc,
        track.Squawk,
        track.Emergency,
        track.Callsign,
        track.Registration,
        track.Latitude,
        track.Longitude,
        track.AltitudeFeet);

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

                // Keep the saved last-heard times current, so a restart doesn't end an alert
                // for an aircraft that is still being heard.
                lock (_publishGate)
                {
                    if (GetAlerts().Any(alert => alert.IsActive))
                    {
                        SaveAlerts();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
