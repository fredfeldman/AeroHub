using System.Text;
using AeroHub.Contracts;
using AeroHub.Core;
using AeroHub.Infrastructure.Feeders;

namespace AeroHub.Infrastructure;

/// <summary>
/// Shares live aircraft as BaseStation (SBS-1): a local server that SBS readers (Virtual
/// Radar Server, PlanePlotter, tar1090 via readsb...) connect to, and an outbound push to a
/// receiver's SBS input. Every track update with an ICAO address becomes SBS lines. The Beast
/// feeders are listed but unavailable: Beast carries raw Mode S frames, and AeroHub only
/// receives decoded tracks.
/// </summary>
public sealed class FeederManager : IFeederManager, IDisposable
{
    public const string SbsServerId = "sbs-server";
    public const string SbsOutboundId = "sbs-outbound";
    private const int MaximumDiagnostics = 200;
    private const string BeastUnavailable = "Beast output needs raw Mode S frames. AeroHub receives decoded tracks (dump1090 JSON, imports), so it can't produce Beast; use the SBS-1 feeders instead.";
    private const int MaximumRememberedAircraft = 5000;
    private static readonly TimeSpan PublishInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SnapshotMaximumAge = TimeSpan.FromMinutes(1);

    private readonly IClock _clock;
    private readonly IAircraftTrackStore? _trackStore;
    private readonly ISettingsStore? _settingsStore;
    private readonly object _gate = new();
    private readonly List<FeederDiagnostic> _diagnostics = [];
    private readonly Dictionary<string, FeederStatusSnapshot> _feeders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SbsOutput> _outputs = new(StringComparer.OrdinalIgnoreCase);

    // Position time last sent per aircraft: an update that doesn't move it on only changed the
    // squawk, so only the squawk line goes out rather than the old position again.
    private readonly Dictionary<string, DateTimeOffset> _lastPositionSentAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _disposed = new();
    private int _diagnosticSequence;

    public FeederManager(IClock clock, IAircraftTrackStore? trackStore = null, ISettingsStore? settingsStore = null)
    {
        _clock = clock;
        _trackStore = trackStore;
        _settingsStore = settingsStore;

        var defaults = new List<FeederStatusSnapshot>
        {
            new(SbsServerId, "Local SBS-1 (BaseStation) server", "SBS-1 readers on this machine or network", FeederProtocol.BaseStationSbs1, FeederMode.ServerListener, SourceState.Offline, "127.0.0.1", 30003, null, 0, 0, 0, 0, null, null),
            new(SbsOutboundId, "SBS-1 (BaseStation) outbound push", "A receiver's SBS input, e.g. readsb --net-sbs-in-port", FeederProtocol.BaseStationSbs1, FeederMode.OutboundPush, SourceState.Offline, "127.0.0.1", 30008, null, 0, 0, 0, 0, null, null),
            new("flightaware-beast-outbound", "Beast binary outbound push", "FlightAware PiAware / Beast inputs", FeederProtocol.BeastBinary, FeederMode.OutboundPush, SourceState.Offline, null, 30005, null, 0, 0, 0, 0, null, null, IsAvailable: false, UnavailableReason: BeastUnavailable),
            new("flightaware-local-beast-server", "Local Beast port 30005 server", "PiAware and other Beast readers", FeederProtocol.BeastBinary, FeederMode.ServerListener, SourceState.Offline, null, 30005, null, 0, 0, 0, 0, null, null, IsAvailable: false, UnavailableReason: BeastUnavailable),
        };

        var saved = _settingsStore?.GetSettings().Feeders ?? [];

        foreach (var feeder in defaults)
        {
            var settings = feeder.IsAvailable ? saved.FirstOrDefault(entry => string.Equals(entry.FeederId, feeder.Id, StringComparison.OrdinalIgnoreCase)) : null;
            _feeders[feeder.Id] = feeder with
            {
                Host = !string.IsNullOrWhiteSpace(settings?.Host) ? settings.Host : feeder.Host,
                Port = settings?.Port is >= 1 and <= 65535 ? settings.Port : feeder.Port,
                StationId = string.IsNullOrWhiteSpace(settings?.StationId) ? feeder.StationId : settings.StationId,
            };
        }

        if (_trackStore is not null)
        {
            _trackStore.TrackUpdated += OnTrackUpdated;
        }

        _ = PublishCountersAsync(_disposed.Token);

        foreach (var settings in saved.Where(entry => entry.AutoStart && _feeders.TryGetValue(entry.FeederId, out var feeder) && feeder.IsAvailable))
        {
            _ = AutoStartAsync(settings.FeederId);
        }
    }

    public event EventHandler<FeederDiagnostic>? DiagnosticReceived;

    public event EventHandler<FeederStatusSnapshot>? FeederStateChanged;

    /// <summary>First reconnect delay for the outbound push; it doubles up to a minute.</summary>
    public TimeSpan OutboundRetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    public IReadOnlyList<FeederStatusSnapshot> GetFeeders()
    {
        lock (_gate)
        {
            return _feeders.Values.OrderBy(feeder => feeder.Id).ToArray();
        }
    }

    public IReadOnlyList<FeederDiagnostic> GetDiagnostics(int limit)
    {
        var boundedLimit = Math.Clamp(limit, 1, MaximumDiagnostics);

        lock (_gate)
        {
            return _diagnostics
                .OrderByDescending(diagnostic => diagnostic.OccurredAtUtc)
                .Take(boundedLimit)
                .ToArray();
        }
    }

    public async Task<FeederStatusSnapshot> StartFeederAsync(FeederStartRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var feeder = GetFeeder(request.FeederId);

        if (!feeder.IsAvailable)
        {
            throw new InvalidOperationException(feeder.UnavailableReason ?? $"{feeder.Name} is not available.");
        }

        var host = string.IsNullOrWhiteSpace(request.Host) ? feeder.Host ?? "127.0.0.1" : request.Host.Trim();
        var port = request.Port ?? feeder.Port;

        if (port is < 1 or > 65535)
        {
            throw new InvalidOperationException($"Port {port} is not a valid TCP port.");
        }

        SbsOutput output = feeder.Mode == FeederMode.ServerListener
            ? new SbsServerOutput(host, port, () => _clock.UtcNow, (severity, code, message) => AddDiagnostic(feeder.Id, severity, code, message))
            : new SbsOutboundOutput(host, port, () => _clock.UtcNow, (severity, code, message) => AddDiagnostic(feeder.Id, severity, code, message)) { RetryDelay = OutboundRetryDelay };

        lock (_gate)
        {
            if (!_outputs.TryAdd(feeder.Id, output))
            {
                throw new InvalidOperationException($"{feeder.Name} is already running; stop it first.");
            }
        }

        try
        {
            await output.StartAsync(cancellationToken);
        }
        catch (InvalidOperationException exception)
        {
            lock (_gate)
            {
                _outputs.Remove(feeder.Id);
            }

            await output.DisposeAsync();
            SetFeeder(GetFeeder(feeder.Id) with { State = SourceState.Failed, Host = host, Port = port, LastError = exception.Message });
            AddDiagnostic(feeder.Id, "Error", "FEEDER_START_FAILED", exception.Message);
            throw;
        }

        FeederStatusSnapshot? updated = GetFeeder(feeder.Id) with
        {
            State = output.State,
            Host = host,
            Port = port,
            StationId = string.IsNullOrWhiteSpace(request.StationId) ? feeder.StationId : request.StationId.Trim(),
            ConnectedClients = 0,
            FramesSent = 0,
            BytesSent = 0,
            FramesDropped = 0,
            LastSentAtUtc = null,
            LastError = null,
        };

        // A Stop that took the output while it was starting owns the feeder's state; publish
        // "running" only while this output is still the registered one.
        lock (_gate)
        {
            if (!(_outputs.TryGetValue(feeder.Id, out var registered) && ReferenceEquals(registered, output)))
            {
                updated = null;
            }
            else
            {
                _feeders[feeder.Id] = updated;
            }
        }

        if (updated is null)
        {
            await output.DisposeAsync();
            return GetFeeder(feeder.Id);
        }

        FeederStateChanged?.Invoke(this, GetFeeder(feeder.Id));
        PersistFeederSettings();
        AddDiagnostic(feeder.Id, "Info", "FEEDER_STARTED", feeder.Mode == FeederMode.ServerListener
            ? $"Serving SBS-1 on {host}:{port}."
            : $"Pushing SBS-1 to {host}:{port}.");
        return updated;
    }

    public async Task<FeederStatusSnapshot> StopFeederAsync(string feederId, CancellationToken cancellationToken = default)
    {
        var feeder = GetFeeder(feederId);
        SbsOutput? output;

        lock (_gate)
        {
            _outputs.Remove(feeder.Id, out output);
        }

        if (output is not null)
        {
            await output.DisposeAsync();
        }

        var updated = WithCounters(GetFeeder(feeder.Id), output) with { State = SourceState.Offline, ConnectedClients = 0 };
        SetFeeder(updated);
        PersistFeederSettings();
        AddDiagnostic(feeder.Id, "Info", "FEEDER_STOPPED", $"Stopped {feeder.Name}.");
        return updated;
    }

    /// <summary>
    /// Sends every current aircraft with a recent position right away, instead of waiting for
    /// their next updates. Useful after a reader connects, and to check a feed end to end.
    /// </summary>
    public Task<FeederStatusSnapshot> SendTestFrameAsync(string feederId, CancellationToken cancellationToken = default)
    {
        var feeder = GetFeeder(feederId);
        SbsOutput? output;

        lock (_gate)
        {
            _outputs.TryGetValue(feeder.Id, out output);
        }

        if (output is null)
        {
            throw new InvalidOperationException($"{feeder.Name} is not running. Start it before sending aircraft.");
        }

        var now = _clock.UtcNow;
        var tracks = (_trackStore?.GetCurrentTracks() ?? [])
            .Where(track => !track.IsStale && now - track.UpdatedAtUtc <= SnapshotMaximumAge)
            .Select(track => SbsFormatter.FormatTrack(track, now))
            .Where(lines => lines.Count > 0)
            .ToArray();

        if (tracks.Length == 0)
        {
            throw new InvalidOperationException("There are no aircraft updated in the last minute to send.");
        }

        foreach (var lines in tracks)
        {
            output.Send(ToChunk(lines));
        }

        AddDiagnostic(feeder.Id, "Info", "FEEDER_SNAPSHOT_SENT", $"Queued {tracks.Length} current aircraft ({tracks.Sum(lines => lines.Count)} SBS lines).");
        return Task.FromResult(GetFeeder(feeder.Id));
    }

    public void Dispose()
    {
        _disposed.Cancel();

        if (_trackStore is not null)
        {
            _trackStore.TrackUpdated -= OnTrackUpdated;
        }

        SbsOutput[] outputs;

        lock (_gate)
        {
            outputs = [.. _outputs.Values];
            _outputs.Clear();
        }

        foreach (var output in outputs)
        {
            output.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private async Task AutoStartAsync(string feederId)
    {
        try
        {
            await StartFeederAsync(new FeederStartRequest(feederId));
        }
        catch (InvalidOperationException)
        {
            // StartFeederAsync already recorded the failure on the feeder and in diagnostics.
        }
    }

    private void OnTrackUpdated(object? sender, AircraftTrackSnapshot track)
    {
        SbsOutput[] outputs;
        bool statusOnly;

        lock (_gate)
        {
            // Kept even with no output running, so a reader that connects later isn't sent an
            // old position as new when only the squawk changes.
            statusOnly = _lastPositionSentAt.TryGetValue(track.AircraftIdentifier, out var lastSentAt) && track.UpdatedAtUtc <= lastSentAt;

            if (!statusOnly)
            {
                if (_lastPositionSentAt.Count >= MaximumRememberedAircraft && !_lastPositionSentAt.ContainsKey(track.AircraftIdentifier))
                {
                    ForgetOldestPositions();
                }

                _lastPositionSentAt[track.AircraftIdentifier] = track.UpdatedAtUtc;
            }

            if (_outputs.Count == 0)
            {
                return;
            }

            outputs = [.. _outputs.Values];
        }

        var lines = SbsFormatter.FormatTrack(track, _clock.UtcNow, statusOnly);

        if (lines.Count == 0)
        {
            return;
        }

        var chunk = ToChunk(lines);

        foreach (var output in outputs)
        {
            output.Send(chunk);
        }
    }

    /// <summary>
    /// Drops the older half of the remembered position times. Halving rather than removing one
    /// keeps the sort rare: it runs once per <see cref="MaximumRememberedAircraft"/>/2 new aircraft.
    /// Forgetting an aircraft only means its next status-only change resends its last position.
    /// </summary>
    private void ForgetOldestPositions()
    {
        foreach (var key in _lastPositionSentAt.OrderBy(pair => pair.Value).Take(_lastPositionSentAt.Count / 2).Select(pair => pair.Key).ToArray())
        {
            _lastPositionSentAt.Remove(key);
        }
    }

    private static SbsChunk ToChunk(IReadOnlyList<string> lines) => new(Encoding.ASCII.GetBytes(string.Concat(lines)), lines.Count);

    /// <summary>Counters change with every track; the UI hears about them once a second.</summary>
    private async Task PublishCountersAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(PublishInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                KeyValuePair<string, SbsOutput>[] outputs;

                lock (_gate)
                {
                    outputs = [.. _outputs];
                }

                foreach (var (id, output) in outputs)
                {
                    FeederStatusSnapshot? updated = null;

                    // Checked and written under the lock: a feeder stopped since the list was
                    // taken is Offline now, and this tick must not put it back Online.
                    lock (_gate)
                    {
                        if (!_outputs.TryGetValue(id, out var registered) || !ReferenceEquals(registered, output))
                        {
                            continue;
                        }

                        var current = _feeders[id];
                        var next = WithCounters(current, output) with
                        {
                            State = output.State,
                            LastError = output.LastError,
                            ConnectedClients = output.ConnectedClients,
                        };

                        if (next != current)
                        {
                            _feeders[id] = next;
                            updated = next;
                        }
                    }

                    if (updated is not null)
                    {
                        FeederStateChanged?.Invoke(this, updated);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static FeederStatusSnapshot WithCounters(FeederStatusSnapshot feeder, SbsOutput? output)
    {
        return output is null
            ? feeder
            : feeder with
            {
                FramesSent = output.LinesSent,
                BytesSent = output.BytesSent,
                FramesDropped = output.LinesDropped,
                LastSentAtUtc = output.LastSentAtUtc ?? feeder.LastSentAtUtc,
            };
    }

    private FeederStatusSnapshot GetFeeder(string feederId)
    {
        // A request body can leave the id out, and a null key would throw a bare 500.
        if (string.IsNullOrWhiteSpace(feederId))
        {
            throw new InvalidOperationException("A feeder id is required.");
        }

        lock (_gate)
        {
            return _feeders.TryGetValue(feederId, out var feeder)
                ? feeder
                : throw new InvalidOperationException($"Unknown feeder '{feederId}'.");
        }
    }

    private void SetFeeder(FeederStatusSnapshot snapshot)
    {
        lock (_gate)
        {
            _feeders[snapshot.Id] = snapshot;
        }

        FeederStateChanged?.Invoke(this, snapshot);
    }

    private void PersistFeederSettings()
    {
        if (_settingsStore is null)
        {
            return;
        }

        List<FeederSettings> feederSettings;

        lock (_gate)
        {
            feederSettings = _feeders.Values
                .Where(feeder => feeder.IsAvailable)
                .Select(feeder => new FeederSettings(feeder.Id, feeder.Host ?? string.Empty, feeder.Port, feeder.StationId ?? string.Empty, AutoStart: _outputs.ContainsKey(feeder.Id)))
                .ToList();
        }

        _settingsStore.UpdateSettings(current => current with { Feeders = feederSettings });
    }

    private void AddDiagnostic(string feederId, string severity, string code, string message)
    {
        var diagnostic = new FeederDiagnostic(
            $"feeder-diag-{Interlocked.Increment(ref _diagnosticSequence)}",
            _clock.UtcNow,
            feederId,
            severity,
            code,
            message);

        lock (_gate)
        {
            _diagnostics.Add(diagnostic);

            if (_diagnostics.Count > MaximumDiagnostics)
            {
                _diagnostics.RemoveRange(0, _diagnostics.Count - MaximumDiagnostics);
            }
        }

        DiagnosticReceived?.Invoke(this, diagnostic);
    }
}
