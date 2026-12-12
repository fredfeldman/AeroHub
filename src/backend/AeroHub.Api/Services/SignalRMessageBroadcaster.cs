using AeroHub.Api.Hubs;
using AeroHub.Contracts;
using AeroHub.Core;
using Microsoft.AspNetCore.SignalR;

namespace AeroHub.Api.Services;

public sealed class SignalRMessageBroadcaster(
    IMessageBus messageBus,
    IImportManager importManager,
    ISyntheticRfStreamService syntheticRfStreamService,
    IAircraftTrackStore aircraftTrackStore,
    IRemoteIdObservationStore remoteIdObservationStore,
    IRemoteIdFeedManager remoteIdFeedManager,
    ISondeTrackStore sondeTrackStore,
    ISondeFeedManager sondeFeedManager,
    IExternalDecoderProcessManager externalDecoderProcessManager,
    IHardwareSourceManager hardwareSourceManager,
    IWefaxReplayService wefaxReplayService,
    IDump1090NetworkImportManager dump1090ImportManager,
    IFeederManager feederManager,
    ISettingsStore settingsStore,
    IAircraftAlertMonitor alertMonitor,
    IHubContext<AeroHubHub> hubContext,
    IConfiguration configuration,
    ILogger<SignalRMessageBroadcaster> logger) : IHostedService
{
    public const string AircraftBatchEvent = "aircraft.batch";
    public const int DefaultAircraftBatchIntervalMilliseconds = 250;

    // The tick's sends go out one after another; a connection that has stopped reading would
    // otherwise hold up every client's updates until SignalR times it out (30 s).
    private static readonly TimeSpan TickSendTimeout = TimeSpan.FromSeconds(5);

    // Aircraft tracks update far faster than a browser needs to redraw them (every poll, for
    // every aircraft in view). They are coalesced per aircraft and sent as one batch per tick.
    private readonly CoalescingBuffer<AircraftTrackSnapshot> _aircraftUpdates = new();

    // Latest telemetry per sonde, sent on the tick: a radiosonde upload upserts every line, and
    // one send per line flooded every console.
    private readonly CoalescingBuffer<SondeTelemetrySnapshot> _sondeUpdates = new();

    // Messages, import diagnostics and Remote ID observations go out on the same tick, only the
    // newest of each: the console keeps 25 messages, 25 diagnostics and 100 observations, so
    // a bulk import sends at most that many per tick instead of one event per line.
    public const int RecentMessagesPerFlush = 25;
    public const int RecentDiagnosticsPerFlush = 25;
    public const int RecentRemoteIdObservationsPerFlush = 100;
    private readonly RecentBuffer<NormalizedAviationMessage> _messages = new(RecentMessagesPerFlush);
    private readonly RecentBuffer<ImportDiagnostic> _importDiagnostics = new(RecentDiagnosticsPerFlush);
    private readonly RecentBuffer<RemoteIdObservation> _remoteIdObservations = new(RecentRemoteIdObservationsPerFlush);

    // A live Remote ID feed changes its counters on every report and can reject a burst of
    // them at once: the console gets the latest feed state, and the newest diagnostics, per tick.
    public const int RecentRemoteIdFeedDiagnosticsPerFlush = 25;
    private readonly CoalescingBuffer<RemoteIdFeedSnapshot> _remoteIdFeedUpdates = new();
    private readonly RecentBuffer<RemoteIdFeedDiagnostic> _remoteIdFeedDiagnostics = new(RecentRemoteIdFeedDiagnosticsPerFlush);

    // The StratoTrace sonde feed likewise updates its counters on every frame.
    private readonly CoalescingBuffer<SondeFeedSnapshot> _sondeFeedUpdates = new();
    private readonly RecentBuffer<SondeFeedDiagnostic> _sondeFeedDiagnostics = new(RecentRemoteIdFeedDiagnosticsPerFlush);
    private CancellationTokenSource? _flushCts;
    private Task? _flushLoop;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var intervalMilliseconds = Math.Clamp(
            configuration.GetValue("SignalR:AircraftBatchIntervalMilliseconds", DefaultAircraftBatchIntervalMilliseconds),
            50,
            5000);
        _flushCts = new CancellationTokenSource();
        _flushLoop = RunAircraftFlushLoopAsync(TimeSpan.FromMilliseconds(intervalMilliseconds), _flushCts.Token);

        messageBus.MessageReceived += OnMessageReceived;
        importManager.DiagnosticReceived += OnImportDiagnosticReceived;
        importManager.ImportStateChanged += OnImportStateChanged;
        syntheticRfStreamService.SpectrumFrameProduced += OnSpectrumFrameProduced;
        syntheticRfStreamService.WaterfallRowsProduced += OnWaterfallRowsProduced;
        syntheticRfStreamService.MetricsUpdated += OnStreamMetricsUpdated;
        aircraftTrackStore.TrackUpdated += OnAircraftTrackUpdated;
        aircraftTrackStore.TracksPruned += OnAircraftTracksPruned;
        remoteIdObservationStore.ObservationReceived += OnRemoteIdObservationReceived;
        remoteIdObservationStore.SnapshotChanged += OnRemoteIdObservationSnapshotChanged;
        remoteIdFeedManager.StateChanged += OnRemoteIdFeedStateChanged;
        remoteIdFeedManager.DiagnosticReceived += OnRemoteIdFeedDiagnosticReceived;
        sondeTrackStore.TrackUpdated += OnSondeTrackUpdated;
        sondeFeedManager.StateChanged += OnSondeFeedStateChanged;
        sondeFeedManager.DiagnosticReceived += OnSondeFeedDiagnosticReceived;
        externalDecoderProcessManager.DiagnosticReceived += OnExternalDecoderDiagnosticReceived;
        externalDecoderProcessManager.ProcessStateChanged += OnExternalDecoderProcessStateChanged;
        hardwareSourceManager.DiagnosticReceived += OnHardwareSourceDiagnosticReceived;
        hardwareSourceManager.SourceStateChanged += OnHardwareSourceStateChanged;
        wefaxReplayService.LinesPublished += OnWefaxLinesPublished;
        wefaxReplayService.StateChanged += OnWefaxStateChanged;
        dump1090ImportManager.DiagnosticReceived += OnDump1090DiagnosticReceived;
        dump1090ImportManager.ConnectionStateChanged += OnDump1090ConnectionStateChanged;
        feederManager.DiagnosticReceived += OnFeederDiagnosticReceived;
        feederManager.FeederStateChanged += OnFeederStateChanged;
        settingsStore.SettingsChanged += OnSettingsChanged;
        alertMonitor.AlertRaised += OnAlertRaised;
        alertMonitor.AlertCleared += OnAlertCleared;
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        messageBus.MessageReceived -= OnMessageReceived;
        importManager.DiagnosticReceived -= OnImportDiagnosticReceived;
        importManager.ImportStateChanged -= OnImportStateChanged;
        syntheticRfStreamService.SpectrumFrameProduced -= OnSpectrumFrameProduced;
        syntheticRfStreamService.WaterfallRowsProduced -= OnWaterfallRowsProduced;
        syntheticRfStreamService.MetricsUpdated -= OnStreamMetricsUpdated;
        aircraftTrackStore.TrackUpdated -= OnAircraftTrackUpdated;
        aircraftTrackStore.TracksPruned -= OnAircraftTracksPruned;
        remoteIdObservationStore.ObservationReceived -= OnRemoteIdObservationReceived;
        remoteIdObservationStore.SnapshotChanged -= OnRemoteIdObservationSnapshotChanged;
        remoteIdFeedManager.StateChanged -= OnRemoteIdFeedStateChanged;
        remoteIdFeedManager.DiagnosticReceived -= OnRemoteIdFeedDiagnosticReceived;
        sondeTrackStore.TrackUpdated -= OnSondeTrackUpdated;
        sondeFeedManager.StateChanged -= OnSondeFeedStateChanged;
        sondeFeedManager.DiagnosticReceived -= OnSondeFeedDiagnosticReceived;
        externalDecoderProcessManager.DiagnosticReceived -= OnExternalDecoderDiagnosticReceived;
        externalDecoderProcessManager.ProcessStateChanged -= OnExternalDecoderProcessStateChanged;
        hardwareSourceManager.DiagnosticReceived -= OnHardwareSourceDiagnosticReceived;
        hardwareSourceManager.SourceStateChanged -= OnHardwareSourceStateChanged;
        wefaxReplayService.LinesPublished -= OnWefaxLinesPublished;
        wefaxReplayService.StateChanged -= OnWefaxStateChanged;
        dump1090ImportManager.DiagnosticReceived -= OnDump1090DiagnosticReceived;
        dump1090ImportManager.ConnectionStateChanged -= OnDump1090ConnectionStateChanged;
        feederManager.DiagnosticReceived -= OnFeederDiagnosticReceived;
        feederManager.FeederStateChanged -= OnFeederStateChanged;
        settingsStore.SettingsChanged -= OnSettingsChanged;
        alertMonitor.AlertRaised -= OnAlertRaised;
        alertMonitor.AlertCleared -= OnAlertCleared;

        // The host can call StopAsync more than once during shutdown; only the first call
        // takes ownership of the flush loop.
        var flushCts = Interlocked.Exchange(ref _flushCts, null);

        if (flushCts is null)
        {
            return;
        }

        await flushCts.CancelAsync().ConfigureAwait(false);

        if (_flushLoop is { } flushLoop)
        {
            await flushLoop.ConfigureAwait(false);
        }

        flushCts.Dispose();
    }

    private async Task RunAircraftFlushLoopAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(interval);

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                // Shutdown cancels the tick's sends too, so StopAsync doesn't wait on a stuck client.
                using var tick = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                tick.CancelAfter(TickSendTimeout);
                var token = tick.Token;

                await FlushAircraftUpdatesAsync(token).ConfigureAwait(false);
                await FlushSondeUpdatesAsync(token).ConfigureAwait(false);
                await FlushRecentAsync(_messages, "message.received", message => message.Id, token).ConfigureAwait(false);
                await FlushRecentAsync(_importDiagnostics, "import.diagnostic", diagnostic => diagnostic.Id, token).ConfigureAwait(false);
                await FlushRecentAsync(_remoteIdObservations, "remote-id.observation", observation => observation.Id, token).ConfigureAwait(false);
                await FlushRemoteIdFeedUpdatesAsync(token).ConfigureAwait(false);
                await FlushRecentAsync(_remoteIdFeedDiagnostics, "remote-id.feed.diagnostic", diagnostic => diagnostic.Id, token).ConfigureAwait(false);
                foreach (var snapshot in _sondeFeedUpdates.Drain())
                {
                    await BroadcastAsync("sonde.feed.updated", snapshot, snapshot.Id, token).ConfigureAwait(false);
                }

                await FlushRecentAsync(_sondeFeedDiagnostics, "sonde.feed.diagnostic", diagnostic => diagnostic.Id, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private Task FlushAircraftUpdatesAsync(CancellationToken cancellationToken)
    {
        var batch = _aircraftUpdates.Drain();
        return batch.Count == 0 ? Task.CompletedTask : BroadcastAsync(AircraftBatchEvent, batch, $"{batch.Count} aircraft", cancellationToken);
    }

    private async Task FlushSondeUpdatesAsync(CancellationToken cancellationToken)
    {
        foreach (var track in _sondeUpdates.Drain())
        {
            await BroadcastAsync("sonde.updated", track, track.Serial, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task FlushRemoteIdFeedUpdatesAsync(CancellationToken cancellationToken)
    {
        foreach (var snapshot in _remoteIdFeedUpdates.Drain())
        {
            await BroadcastAsync("remote-id.feed.updated", snapshot, snapshot.Id, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task FlushRecentAsync<T>(RecentBuffer<T> buffer, string eventName, Func<T, string> id, CancellationToken cancellationToken)
    {
        var (items, skipped) = buffer.Drain();

        if (skipped > 0)
        {
            logger.LogDebug("Sent the newest {Count} {EventName} events of {Total} this tick.", items.Count, eventName, items.Count + skipped);
        }

        foreach (var item in items)
        {
            await BroadcastAsync(eventName, item, id(item), cancellationToken).ConfigureAwait(false);
        }
    }

    private void OnMessageReceived(object? sender, NormalizedAviationMessage message) => _messages.Add(message);

    private void OnImportDiagnosticReceived(object? sender, ImportDiagnostic diagnostic) => _importDiagnostics.Add(diagnostic);

    private void OnImportStateChanged(object? sender, ImportStateSnapshot snapshot)
    {
        _ = BroadcastAsync("import.updated", snapshot, snapshot.Id);
    }

    private void OnSpectrumFrameProduced(object? sender, SpectrumFrame frame)
    {
        _ = BroadcastAsync("spectrum.frame", frame, $"{frame.SourceId}:{frame.Sequence}");
    }

    private void OnWaterfallRowsProduced(object? sender, WaterfallRows rows)
    {
        _ = BroadcastAsync("waterfall.rows", rows, $"{rows.SourceId}:{rows.FirstSequence}");
    }

    private void OnStreamMetricsUpdated(object? sender, StreamMetricsSnapshot metrics)
    {
        _ = BroadcastAsync("stream.metrics", metrics, metrics.SourceId);
    }

    private void OnAircraftTrackUpdated(object? sender, AircraftTrackSnapshot track)
    {
        _aircraftUpdates.Add(track.AircraftIdentifier, track);
    }

    private void OnAircraftTracksPruned(object? sender, EventArgs eventArgs)
    {
        _ = BroadcastAsync("aircraft.snapshot", aircraftTrackStore.GetCurrentTracks(), "aircraft-retention");
    }

    private void OnRemoteIdObservationReceived(object? sender, RemoteIdObservation observation) => _remoteIdObservations.Add(observation);

    private void OnRemoteIdObservationSnapshotChanged(object? sender, EventArgs eventArgs)
    {
        _ = BroadcastAsync("remote-id.observation.snapshot", remoteIdObservationStore.GetRecent(100), "remote-id-observations");
    }

    private void OnRemoteIdFeedStateChanged(object? sender, RemoteIdFeedSnapshot snapshot) => _remoteIdFeedUpdates.Add(snapshot.Id, snapshot);

    private void OnRemoteIdFeedDiagnosticReceived(object? sender, RemoteIdFeedDiagnostic diagnostic) => _remoteIdFeedDiagnostics.Add(diagnostic);

    private void OnSondeFeedStateChanged(object? sender, SondeFeedSnapshot snapshot) => _sondeFeedUpdates.Add(snapshot.Id, snapshot);

    private void OnSondeFeedDiagnosticReceived(object? sender, SondeFeedDiagnostic diagnostic) => _sondeFeedDiagnostics.Add(diagnostic);

    private void OnSondeTrackUpdated(object? sender, SondeTelemetrySnapshot track)
    {
        _sondeUpdates.Add(track.Serial, track);
    }

    private void OnExternalDecoderDiagnosticReceived(object? sender, ExternalDecoderDiagnostic diagnostic)
    {
        _ = BroadcastAsync("external.diagnostic", diagnostic, diagnostic.Id);
    }

    private void OnExternalDecoderProcessStateChanged(object? sender, ExternalDecoderProcessSnapshot snapshot)
    {
        _ = BroadcastAsync("external.updated", snapshot, snapshot.Id);
    }

    private void OnHardwareSourceDiagnosticReceived(object? sender, HardwareSourceDiagnostic diagnostic)
    {
        _ = BroadcastAsync("hardware.diagnostic", diagnostic, diagnostic.Id);
    }

    private void OnHardwareSourceStateChanged(object? sender, HardwareSourceSnapshot snapshot)
    {
        _ = BroadcastAsync("hardware.updated", snapshot, snapshot.Id);
    }

    private void OnWefaxLinesPublished(object? sender, WefaxLineBatch batch)
    {
        _ = BroadcastAsync("wefax.lines", batch, $"{batch.SourceId}:{batch.FirstSequence}");
    }

    private void OnWefaxStateChanged(object? sender, WefaxDecoderState state)
    {
        _ = BroadcastAsync("wefax.state", state, state.SourceId);
    }

    private void OnDump1090DiagnosticReceived(object? sender, ImportDiagnostic diagnostic)
    {
        _ = BroadcastAsync("dump1090.diagnostic", diagnostic, diagnostic.Id);
    }

    private void OnDump1090ConnectionStateChanged(object? sender, Dump1090ConnectionSnapshot snapshot)
    {
        _ = BroadcastAsync("dump1090.updated", snapshot, snapshot.ImportId);
    }

    private void OnFeederDiagnosticReceived(object? sender, FeederDiagnostic diagnostic)
    {
        _ = BroadcastAsync("feeder.diagnostic", diagnostic, diagnostic.Id);
    }

    private void OnFeederStateChanged(object? sender, FeederStatusSnapshot snapshot)
    {
        _ = BroadcastAsync("feeder.updated", snapshot, snapshot.Id);
    }

    private void OnSettingsChanged(object? sender, DecoderSettings settings)
    {
        _ = BroadcastAsync("settings.updated", settings, "decoder-settings");
    }

    // Sent straight away rather than with the aircraft batch: an emergency shouldn't wait.
    private void OnAlertRaised(object? sender, AircraftAlert alert)
    {
        _ = BroadcastAsync("alert.raised", alert, alert.Id);
    }

    private void OnAlertCleared(object? sender, AircraftAlert alert)
    {
        _ = BroadcastAsync("alert.cleared", alert, alert.Id);
    }

    private async Task BroadcastAsync<T>(string eventName, T payload, string payloadId, CancellationToken cancellationToken = default)
    {
        try
        {
            await hubContext.Clients.All.SendAsync(eventName, payload, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A client too slow to take this tick's updates (or shutdown); the rest of the tick
            // is skipped the same way, and the next tick carries the newer state.
            logger.LogDebug("Gave up sending {EventName} payload {PayloadId} within the tick.", eventName, payloadId);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to broadcast {EventName} payload {PayloadId}.", eventName, payloadId);
        }
    }
}