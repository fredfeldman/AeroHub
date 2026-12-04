namespace AeroHub.Contracts;

public sealed record HardwareSourceCapabilities(
    double MinimumSampleRateHz,
    double MaximumSampleRateHz,
    double MaximumBandwidthHz,
    double MinimumFrequencyMHz,
    double MaximumFrequencyMHz,
    IReadOnlyList<string> GainControls,
    bool RequiresExclusiveOwnership,
    string StreamFraming,
    bool AcknowledgesTuneCommands);

public sealed record HardwareSourceMetrics(
    string SourceId,
    SourceState State,
    double ConfiguredSampleRateHz,
    double ConfiguredBandwidthHz,
    double? TunedFrequencyMHz,
    long BuffersReceived,
    long DroppedBuffers,
    int ReconnectCount,
    double? SignalLevelDbfs,
    double? SnrDb,
    int QueueDepth,
    bool IsClipping,
    DateTimeOffset? LastBufferAtUtc);

public sealed record HardwareSourceSnapshot(
    string Id,
    string Name,
    SourceState State,
    string AdapterName,
    string InputKind,
    string? OwnerDecoderId,
    HardwareSourceCapabilities Capabilities,
    HardwareSourceMetrics Metrics,
    string? LastError,
    // Where a network source connects (rtl_tcp: host:port) and what the device reported.
    string? Endpoint = null,
    string? DeviceInfo = null,
    // The rtl_tcp gain last asked for, in dB; null means automatic gain.
    double? GainDb = null);

public sealed record HardwareSourceDiagnostic(
    string Id,
    DateTimeOffset OccurredAtUtc,
    string SourceId,
    string Severity,
    string Code,
    string Message);

public sealed record HardwareSourceStartRequest(
    string SourceId,
    string DecoderId,
    double SampleRateHz,
    double BandwidthHz,
    double? FrequencyMHz,
    bool RequiresExclusiveOwnership,
    // rtl_tcp only: the server to connect to (defaults 127.0.0.1:1234) and a manual gain;
    // no gain means the tuner's automatic gain.
    string? Host = null,
    int? Port = null,
    double? GainDb = null);

public sealed record HardwareSourceSimulationResult(
    string SourceId,
    string Scenario,
    SourceState State,
    long DroppedBuffers,
    int ReconnectCount,
    bool IsClipping,
    string? LastError);
