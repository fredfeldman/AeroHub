using AeroHub.Contracts;

namespace AeroHub.Core;

public interface ISignalSource
{
    SignalSourceSnapshot Snapshot { get; }
}

public interface IDecodedDataSource
{
    DecodedDataSourceSnapshot Snapshot { get; }
}

public interface IImportAdapter
{
    string AdapterName { get; }

    string SourceFormat { get; }
}

public interface IImportManager
{
    event EventHandler<ImportDiagnostic>? DiagnosticReceived;

    event EventHandler<ImportStateSnapshot>? ImportStateChanged;

    IReadOnlyList<ImportStateSnapshot> GetImports();

    IReadOnlyList<ImportDiagnostic> GetDiagnostics(int limit);

    /// <summary>Replays the bundled sample file for an import.</summary>
    Task<ImportReplayResult> StartImportAsync(string importId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs an import over NDJSON the operator supplied instead of the bundled sample. The
    /// stream is read line by line; <paramref name="fileName"/> is used only for provenance.
    /// </summary>
    Task<ImportReplayResult> ImportFileAsync(string importId, Stream content, string fileName, CancellationToken cancellationToken = default);
}

public interface ISpectrumFrameProvider
{
    string SourceId { get; }
}

public interface IDecoderModule
{
    DecoderStateSnapshot Snapshot { get; }
}

public interface IStreamingDecoder : IDecoderModule
{
}

public interface IBatchDecoder : IDecoderModule
{
}

public interface IDecoderManager
{
    IReadOnlyList<DecoderStateSnapshot> GetDecoders();
}

public interface IAircraftTrackStore
{
    event EventHandler<AircraftTrackSnapshot>? TrackUpdated;

    event EventHandler? TracksPruned;

    IReadOnlyList<AircraftTrackSnapshot> GetCurrentTracks();

    bool Upsert(AircraftTrackSnapshot track);

    /// <summary>
    /// Sets a known aircraft's squawk and emergency status without a new position, for a
    /// receiver that hears the squawk while the position is missing or unchanged. False when
    /// the aircraft has no current track or nothing changed. With <paramref name="heardAtUtc"/>,
    /// a report older than the status the track already holds is ignored, so a slower second
    /// receiver can't put back a squawk the aircraft has since changed.
    /// </summary>
    bool UpdateStatus(string aircraftIdentifier, string? squawk, string? emergency, DateTimeOffset? heardAtUtc = null) => false;

    /// <summary>
    /// Completes once every track and position accepted so far is in the record store, for
    /// reads that go to the store directly (such as an aircraft's saved history).
    /// </summary>
    Task FlushAsync() => Task.CompletedTask;

    void PruneOlderThan(DateTimeOffset updatedBeforeUtc);
}

public interface IRemoteIdObservationStore
{
    event EventHandler<RemoteIdObservation>? ObservationReceived;

    event EventHandler? SnapshotChanged;

    IReadOnlyList<RemoteIdObservation> GetRecent(int limit);

    /// <summary>
    /// Adds a new observation. False when it is already held, or is older than every
    /// observation kept (the newest 1,000), so it would be dropped straight away.
    /// </summary>
    bool Add(RemoteIdObservation observation);

    void PruneOlderThan(DateTimeOffset receivedBeforeUtc);

    /// <summary>
    /// Completes once every observation added so far is in the record store, for reads that go
    /// to the store directly (such as an export).
    /// </summary>
    Task FlushAsync() => Task.CompletedTask;
}

public interface IRemoteIdFeedManager
{
    event EventHandler<RemoteIdFeedSnapshot>? StateChanged;

    event EventHandler<RemoteIdFeedDiagnostic>? DiagnosticReceived;

    RemoteIdFeedSnapshot GetStatus();

    IReadOnlyList<RemoteIdFeedDiagnostic> GetDiagnostics(int limit);

    Task<RemoteIdFeedSnapshot> ConnectAsync(RemoteIdFeedConnectRequest request, CancellationToken cancellationToken = default);

    Task<RemoteIdFeedSnapshot> DisconnectAsync(CancellationToken cancellationToken = default);
}

public interface ISondeFeedManager
{
    event EventHandler<SondeFeedSnapshot>? StateChanged;

    event EventHandler<SondeFeedDiagnostic>? DiagnosticReceived;

    SondeFeedSnapshot GetStatus();

    IReadOnlyList<SondeFeedDiagnostic> GetDiagnostics(int limit);

    Task<SondeFeedSnapshot> ConnectAsync(SondeFeedConnectRequest request, CancellationToken cancellationToken = default);

    Task<SondeFeedSnapshot> DisconnectAsync(CancellationToken cancellationToken = default);
}

public interface ISondeTrackStore
{
    event EventHandler<SondeTelemetrySnapshot>? TrackUpdated;

    IReadOnlyList<SondeTelemetrySnapshot> GetCurrentTracks();

    bool Upsert(SondeTelemetrySnapshot track);
}

public readonly record struct AircraftRegistryEntry(string? Registration, string? IcaoTypeCode, string? Operator, bool IsMilitary = false);

public interface IAircraftRegistryLookup
{
    bool TryLookup(string hexAddress, out AircraftRegistryEntry entry);
}

public sealed record AircraftPhotoInfo(
    string ThumbnailUrl,
    string? LargeUrl,
    string? PhotographerName,
    string? SourceLink);

public interface IAircraftPhotoLookup
{
    Task<AircraftPhotoInfo?> GetPhotoAsync(string hexAddress, CancellationToken cancellationToken = default);
}

public interface IExternalDecoderProcessManager
{
    event EventHandler<ExternalDecoderDiagnostic>? DiagnosticReceived;

    event EventHandler<ExternalDecoderProcessSnapshot>? ProcessStateChanged;

    IReadOnlyList<ExternalDecoderProcessSnapshot> GetProcesses();

    IReadOnlyList<ExternalDecoderDiagnostic> GetDiagnostics(int limit);

    Task<ExternalDecoderSimulationResult> SimulateAsync(string processId, string scenario, CancellationToken cancellationToken = default);

    /// <summary>Launches the decoder executable and feeds its JSON output into the message pipeline.</summary>
    Task<ExternalDecoderProcessSnapshot> StartAsync(string processId, ExternalDecoderStartRequest request, CancellationToken cancellationToken = default);

    /// <summary>Stops a launched decoder; it is not restarted.</summary>
    Task<ExternalDecoderProcessSnapshot> StopAsync(string processId, CancellationToken cancellationToken = default);
}

public interface IDump1090NetworkImportManager
{
    event EventHandler<ImportDiagnostic>? DiagnosticReceived;

    event EventHandler<Dump1090ConnectionSnapshot>? ConnectionStateChanged;

    Dump1090ConnectionSnapshot GetStatus();

    IReadOnlyList<ImportDiagnostic> GetDiagnostics(int limit);

    Task<Dump1090ConnectionSnapshot> ConnectAsync(Dump1090ConnectionRequest request, CancellationToken cancellationToken = default);

    Task<Dump1090ConnectionSnapshot> DisconnectAsync(CancellationToken cancellationToken = default);
}

/// <summary>Watches aircraft tracks for emergency squawks and ADS-B emergency status.</summary>
public interface IAircraftAlertMonitor
{
    /// <summary>An aircraft started reporting an emergency (or a different one).</summary>
    event EventHandler<AircraftAlert>? AlertRaised;

    /// <summary>An active alert ended; the alert carries when and why.</summary>
    event EventHandler<AircraftAlert>? AlertCleared;

    /// <summary>Active alerts first (newest first), then recently cleared ones.</summary>
    IReadOnlyList<AircraftAlert> GetAlerts();

    /// <summary>
    /// A status report that doesn't come through the track store, such as a dump1090 entry
    /// with no usable position. Track updates are observed automatically.
    /// </summary>
    void Observe(AircraftStatusReport report);
}
