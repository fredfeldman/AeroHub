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
    ISondeTrackStore sondeTrackStore,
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

    // Aircraft tracks update far faster than a browser needs to redraw them (every poll, for
    // every aircraft in view). They are coalesced per aircraft and sent as one batch per tick.
    private readonly CoalescingBuffer<AircraftTrackSnapshot> _aircraftUpdates = new();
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
        remoteIdObservationStore.ObservationReceived += OnRemoteIdObservationReceived;
        sondeTrackStore.TrackUpdated += OnSondeTrackUpdated;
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
        remoteIdObservationStore.ObservationReceived -= OnRemoteIdObservationReceived;
        sondeTrackStore.TrackUpdated -= OnSondeTrackUpdated;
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
                await FlushAircraftUpdatesAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private Task FlushAircraftUpdatesAsync()
    {
        var batch = _aircraftUpdates.Drain();
        return batch.Count == 0 ? Task.CompletedTask : BroadcastAsync(AircraftBatchEvent, batch, $"{batch.Count} aircraft");
    }

    private void OnMessageReceived(object? sender, NormalizedAviationMessage message)
    {
        _ = BroadcastAsync("message.received", message, message.Id);
    }

    private void OnImportDiagnosticReceived(object? sender, ImportDiagnostic diagnostic)
    {
        _ = BroadcastAsync("import.diagnostic", diagnostic, diagnostic.Id);
    }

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

    private void OnRemoteIdObservationReceived(object? sender, RemoteIdObservation observation)
    {
        _ = BroadcastAsync("remote-id.observation", observation, observation.Id);
    }

    private void OnSondeTrackUpdated(object? sender, SondeTelemetrySnapshot track)
    {
        _ = BroadcastAsync("sonde.updated", track, track.Serial);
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

    private async Task BroadcastAsync<T>(string eventName, T payload, string payloadId)
    {
        try
        {
            await hubContext.Clients.All.SendAsync(eventName, payload);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to broadcast {EventName} payload {PayloadId}.", eventName, payloadId);
        }
    }
}